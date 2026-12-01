using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Operations;

public enum AlarmLifecycleState { Active = 1, Acknowledged = 2, Recovered = 3, Closed = 4 }

public sealed record AlarmOperationalSnapshot(
    Guid TenantId,
    Guid AlarmId,
    Guid DeviceId,
    OperationsSeverity Severity,
    string AlarmType,
    string Summary,
    string CorrelationId,
    DateTimeOffset FirstOccurredAt,
    DateTimeOffset LastOccurredAt,
    AlarmLifecycleState State,
    string? Actor);

public sealed record AlarmProcessingLink(Guid? IncidentId, IncidentStatus? Status, int? Stage, DateTimeOffset? NextEscalationAt,
    Guid? WorkOrderId, string? WorkOrderNumber);

public interface IOperationsStore
{
    ValueTask<IReadOnlyDictionary<Guid, AlarmProcessingLink>> GetAlarmLinksAsync(Guid tenantId, IReadOnlySet<Guid> alarmIds, CancellationToken ct);
    ValueTask AddResponderGroupAsync(ResponderGroup group, CancellationToken cancellationToken = default);
    ValueTask<ResponderGroup?> FindResponderGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<ResponderGroup>> ListResponderGroupsAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask UpdateResponderGroupAsync(ResponderGroup group, long expectedRevision, CancellationToken cancellationToken = default);

    ValueTask AddPolicyAsync(AlarmEscalationPolicy policy, CancellationToken cancellationToken = default);
    ValueTask<AlarmEscalationPolicy?> FindPolicyAsync(Guid tenantId, Guid policyId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListPoliciesAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListEnabledPoliciesAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask UpdatePolicyAsync(AlarmEscalationPolicy policy, long expectedRevision, CancellationToken cancellationToken = default);

    ValueTask<bool> TryAddIncidentAsync(AlarmIncident incident, CancellationToken cancellationToken = default);
    ValueTask<AlarmIncident?> FindIncidentByAlarmAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AlarmIncident>> ListIncidentsAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AlarmIncident>> ListDueIncidentsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask UpdateIncidentAsync(AlarmIncident incident, long expectedRevision, CancellationToken cancellationToken = default);

    ValueTask<bool> TryAddNotificationAsync(OperationsNotification notification, CancellationToken cancellationToken = default);
    ValueTask<OperationsNotification?> FindNotificationAsync(Guid tenantId, Guid notificationId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<OperationsNotification>> ListNotificationsAsync(Guid tenantId, string recipientSubjectId, int limit, CancellationToken cancellationToken = default);
    ValueTask UpdateNotificationAsync(OperationsNotification notification, CancellationToken cancellationToken = default);

    ValueTask AddWorkOrderAsync(WorkOrder workOrder, CancellationToken cancellationToken = default);
    ValueTask<WorkOrder?> FindWorkOrderAsync(Guid tenantId, Guid workOrderId, CancellationToken cancellationToken = default);
    ValueTask<WorkOrder?> FindWorkOrderByAlarmAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkOrder>> ListWorkOrdersAsync(Guid tenantId, WorkOrderStatus? status, int limit, CancellationToken cancellationToken = default);
    ValueTask UpdateWorkOrderAsync(WorkOrder workOrder, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask AddWorkOrderActivityAsync(WorkOrderActivity activity, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<WorkOrderActivity>> ListWorkOrderActivitiesAsync(Guid tenantId, Guid workOrderId, CancellationToken cancellationToken = default);
}

public sealed class OperationsService(
    IOperationsStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public ValueTask<IReadOnlyList<ResponderGroup>> ListResponderGroupsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListResponderGroupsAsync(tenantId, cancellationToken);

    public async ValueTask<ResponderGroup> CreateResponderGroupAsync(
        Guid tenantId,
        string name,
        IReadOnlyList<string> memberSubjectIds,
        CancellationToken cancellationToken = default)
    {
        var group = ResponderGroup.Create(ids.NewGuid(), tenantId, name, memberSubjectIds, timeProvider.GetUtcNow());
        await store.AddResponderGroupAsync(group, cancellationToken);
        return group;
    }

    public async ValueTask<ResponderGroup> DisableResponderGroupAsync(
        Guid tenantId,
        Guid groupId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var group = await GetGroupAsync(tenantId, groupId, cancellationToken);
        if (group.Revision != expectedRevision)
            throw new DomainRuleException("operations.group_revision_conflict", "响应组已被其他操作修改，请刷新后重试。");
        var referenced = (await store.ListEnabledPoliciesAsync(tenantId, cancellationToken))
            .Any(policy => policy.Stages.Any(stage => stage.ResponderGroupId == groupId));
        if (referenced)
            throw new DomainRuleException("operations.group_in_use", "该响应组仍被启用的升级策略使用，不能停用。");
        var disabled = group.Disable(timeProvider.GetUtcNow());
        await store.UpdateResponderGroupAsync(disabled, expectedRevision, cancellationToken);
        return disabled;
    }

    public ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListPoliciesAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListPoliciesAsync(tenantId, cancellationToken);

    public async ValueTask<AlarmEscalationPolicy> CreatePolicyAsync(
        Guid tenantId,
        string name,
        OperationsSeverity minimumSeverity,
        IReadOnlyList<EscalationStage> stages,
        bool autoCreateWorkOrder,
        CancellationToken cancellationToken = default)
    {
        foreach (var stage in stages)
        {
            var group = await GetGroupAsync(tenantId, stage.ResponderGroupId, cancellationToken);
            if (!group.Enabled)
                throw new DomainRuleException("operations.group_disabled", "升级策略不能使用已停用的响应组。");
        }
        var policy = AlarmEscalationPolicy.Create(
            ids.NewGuid(), tenantId, name, minimumSeverity, stages, autoCreateWorkOrder, timeProvider.GetUtcNow());
        await store.AddPolicyAsync(policy, cancellationToken);
        return policy;
    }

    public async ValueTask<AlarmEscalationPolicy> DisablePolicyAsync(
        Guid tenantId,
        Guid policyId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        var policy = await store.FindPolicyAsync(tenantId, policyId, cancellationToken)
            ?? throw new ResourceNotFoundException("operations.policy_not_found", "升级策略不存在。");
        if (policy.Revision != expectedRevision)
            throw new DomainRuleException("operations.policy_revision_conflict", "升级策略已被其他操作修改，请刷新后重试。");
        var disabled = policy.Disable(timeProvider.GetUtcNow());
        await store.UpdatePolicyAsync(disabled, expectedRevision, cancellationToken);
        return disabled;
    }

    public ValueTask<IReadOnlyList<AlarmIncident>> ListIncidentsAsync(
        Guid tenantId,
        int limit,
        CancellationToken cancellationToken = default) =>
        store.ListIncidentsAsync(tenantId, Math.Clamp(limit, 1, 1000), cancellationToken);

    public ValueTask<IReadOnlyList<OperationsNotification>> ListNotificationsAsync(
        Guid tenantId,
        string subjectId,
        int limit,
        CancellationToken cancellationToken = default) =>
        store.ListNotificationsAsync(tenantId, subjectId, Math.Clamp(limit, 1, 500), cancellationToken);

    public async ValueTask<OperationsNotification> MarkNotificationReadAsync(
        Guid tenantId,
        Guid notificationId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        var notification = await store.FindNotificationAsync(tenantId, notificationId, cancellationToken)
            ?? throw new ResourceNotFoundException("operations.notification_not_found", "通知不存在。");
        if (!string.Equals(notification.RecipientSubjectId, subjectId, StringComparison.Ordinal))
            throw new AccessDeniedException("operations.notification_recipient_mismatch", "只能标记自己的通知。");
        var updated = notification.MarkRead(timeProvider.GetUtcNow());
        await store.UpdateNotificationAsync(updated, cancellationToken);
        return updated;
    }

    public ValueTask<IReadOnlyList<WorkOrder>> ListWorkOrdersAsync(
        Guid tenantId,
        WorkOrderStatus? status,
        int limit,
        CancellationToken cancellationToken = default) =>
        store.ListWorkOrdersAsync(tenantId, status, Math.Clamp(limit, 1, 1000), cancellationToken);

    public ValueTask<IReadOnlyList<WorkOrderActivity>> ListWorkOrderActivitiesAsync(
        Guid tenantId,
        Guid workOrderId,
        CancellationToken cancellationToken = default) =>
        store.ListWorkOrderActivitiesAsync(tenantId, workOrderId, cancellationToken);

    public async ValueTask<WorkOrder> CreateWorkOrderAsync(
        AlarmOperationalSnapshot alarm,
        string title,
        string description,
        WorkOrderPriority priority,
        string? assignedTo,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var existing = await store.FindWorkOrderByAlarmAsync(alarm.TenantId, alarm.AlarmId, cancellationToken);
        if (existing is not null) return existing;
        var incident = await store.FindIncidentByAlarmAsync(alarm.TenantId, alarm.AlarmId, cancellationToken);
        var workOrder = WorkOrder.Create(
            ids.NewGuid(), alarm.TenantId, alarm.AlarmId, incident?.Id,
            CreateWorkOrderNumber(timeProvider.GetUtcNow()), title, description, priority,
            assignedTo, actor, timeProvider.GetUtcNow());
        await store.AddWorkOrderAsync(workOrder, cancellationToken);
        await AddActivityAsync(workOrder, "created", actor, "由告警创建工单。", cancellationToken);
        if (incident is not null && incident.WorkOrderId is null)
            await store.UpdateIncidentAsync(incident.LinkWorkOrder(workOrder.Id), incident.Revision, cancellationToken);
        return workOrder;
    }

    public async ValueTask<WorkOrder> TransitionWorkOrderAsync(
        Guid tenantId,
        Guid workOrderId,
        string action,
        string actor,
        string? comment,
        CancellationToken cancellationToken = default)
    {
        var current = await store.FindWorkOrderAsync(tenantId, workOrderId, cancellationToken)
            ?? throw new ResourceNotFoundException("operations.work_order_not_found", "工单不存在。");
        var now = timeProvider.GetUtcNow();
        var updated = action.Trim().ToLowerInvariant() switch
        {
            "accept" => current.Accept(actor, now),
            "start" => current.Start(actor, now),
            "request-verification" => current.RequestVerification(actor, comment ?? string.Empty, now),
            "verify" => current.VerifyAndClose(now),
            "reopen" => current.Reopen(comment ?? string.Empty, now),
            "cancel" => current.Cancel(now),
            _ => throw new DomainRuleException("operations.work_order_action_invalid", "工单操作无效。"),
        };
        await store.UpdateWorkOrderAsync(updated, current.Revision, cancellationToken);
        await AddActivityAsync(updated, action, actor, comment, cancellationToken);
        return updated;
    }

    public async ValueTask<WorkOrderActivity> AddWorkOrderNoteAsync(
        Guid tenantId,
        Guid workOrderId,
        string actor,
        string comment,
        CancellationToken cancellationToken = default)
    {
        var workOrder = await store.FindWorkOrderAsync(tenantId, workOrderId, cancellationToken)
            ?? throw new ResourceNotFoundException("operations.work_order_not_found", "工单不存在。");
        return await AddActivityAsync(workOrder, "note", actor, comment, cancellationToken);
    }

    public async ValueTask ObserveAlarmAsync(
        AlarmOperationalSnapshot alarm,
        CancellationToken cancellationToken = default)
    {
        switch (alarm.State)
        {
            case AlarmLifecycleState.Active:
                await ObserveActiveAlarmAsync(alarm, cancellationToken);
                break;
            case AlarmLifecycleState.Acknowledged:
                await UpdateIncidentStateAsync(alarm, value => value.Acknowledge(alarm.Actor ?? "system", timeProvider.GetUtcNow()), cancellationToken);
                break;
            case AlarmLifecycleState.Recovered:
                await UpdateIncidentStateAsync(alarm, value => value.Recover(timeProvider.GetUtcNow()), cancellationToken);
                break;
            case AlarmLifecycleState.Closed:
                await UpdateIncidentStateAsync(alarm, value => value.Close(timeProvider.GetUtcNow()), cancellationToken);
                break;
        }
    }

    public async ValueTask<int> ProcessDueEscalationsAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        var processed = 0;
        var now = timeProvider.GetUtcNow();
        foreach (var incident in await store.ListDueIncidentsAsync(now, Math.Clamp(limit, 1, 500), cancellationToken))
        {
            var policy = await store.FindPolicyAsync(incident.TenantId, incident.PolicyId, cancellationToken);
            if (policy is null || !policy.Enabled)
            {
                await store.UpdateIncidentAsync(incident.Exhaust(), incident.Revision, cancellationToken);
                processed++;
                continue;
            }
            var nextIndex = incident.CurrentStage;
            if (nextIndex >= policy.Stages.Count)
            {
                await store.UpdateIncidentAsync(incident.Exhaust(), incident.Revision, cancellationToken);
                processed++;
                continue;
            }
            var stage = policy.Stages[nextIndex];
            await NotifyStageAsync(incident, stage, now, cancellationToken);
            DateTimeOffset? nextAt = nextIndex + 1 < policy.Stages.Count
                ? incident.FirstOccurredAt.AddMinutes(policy.Stages[nextIndex + 1].AfterMinutes)
                : null;
            var updated = incident.Escalate(stage.Level, nextAt);
            if (nextAt is null) updated = updated.Exhaust();
            await store.UpdateIncidentAsync(updated, incident.Revision, cancellationToken);
            processed++;
        }
        return processed;
    }

    private async ValueTask ObserveActiveAlarmAsync(
        AlarmOperationalSnapshot alarm,
        CancellationToken cancellationToken)
    {
        var existing = await store.FindIncidentByAlarmAsync(alarm.TenantId, alarm.AlarmId, cancellationToken);
        if (existing is not null)
        {
            var refreshed = existing.Refresh(alarm.Summary, alarm.CorrelationId, alarm.LastOccurredAt);
            await store.UpdateIncidentAsync(refreshed, existing.Revision, cancellationToken);
            return;
        }

        var policy = (await store.ListEnabledPoliciesAsync(alarm.TenantId, cancellationToken))
            .Where(value => alarm.Severity >= value.MinimumSeverity)
            .OrderByDescending(value => value.MinimumSeverity)
            .ThenBy(value => value.CreatedAt)
            .FirstOrDefault();
        if (policy is null) return;

        var incident = AlarmIncident.Create(
            ids.NewGuid(), alarm.TenantId, alarm.AlarmId, alarm.DeviceId, policy, alarm.Severity,
            alarm.AlarmType, alarm.Summary, alarm.CorrelationId, alarm.FirstOccurredAt);
        if (!await store.TryAddIncidentAsync(incident, cancellationToken)) return;
        await NotifyStageAsync(incident, policy.Stages[0], timeProvider.GetUtcNow(), cancellationToken);
        if (policy.Stages.Count == 1)
        {
            var exhausted = incident.Exhaust();
            await store.UpdateIncidentAsync(exhausted, incident.Revision, cancellationToken);
            incident = exhausted;
        }
        if (!policy.AutoCreateWorkOrder) return;
        var firstGroup = await GetGroupAsync(alarm.TenantId, policy.Stages[0].ResponderGroupId, cancellationToken);
        var priority = alarm.Severity switch
        {
            OperationsSeverity.Critical => WorkOrderPriority.Urgent,
            OperationsSeverity.Warning => WorkOrderPriority.High,
            _ => WorkOrderPriority.Normal,
        };
        await CreateWorkOrderAsync(
            alarm, $"处置 {alarm.AlarmType}", alarm.Summary, priority,
            firstGroup.MemberSubjectIds.FirstOrDefault(), "system", cancellationToken);
    }

    private async ValueTask NotifyStageAsync(
        AlarmIncident incident,
        EscalationStage stage,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var group = await GetGroupAsync(incident.TenantId, stage.ResponderGroupId, cancellationToken);
        if (!group.Enabled)
            throw new DomainRuleException("operations.group_disabled", "升级阶段的响应组已停用。");
        foreach (var member in group.MemberSubjectIds)
            await store.TryAddNotificationAsync(
                OperationsNotification.Create(ids.NewGuid(), incident, group.Id, member, stage.Level, now),
                cancellationToken);
    }

    private async ValueTask UpdateIncidentStateAsync(
        AlarmOperationalSnapshot alarm,
        Func<AlarmIncident, AlarmIncident> transition,
        CancellationToken cancellationToken)
    {
        var incident = await store.FindIncidentByAlarmAsync(alarm.TenantId, alarm.AlarmId, cancellationToken);
        if (incident is null) return;
        var updated = transition(incident);
        if (updated != incident)
            await store.UpdateIncidentAsync(updated, incident.Revision, cancellationToken);
    }

    private async ValueTask<ResponderGroup> GetGroupAsync(
        Guid tenantId,
        Guid groupId,
        CancellationToken cancellationToken) =>
        await store.FindResponderGroupAsync(tenantId, groupId, cancellationToken)
        ?? throw new ResourceNotFoundException("operations.group_not_found", "响应组不存在。");

    private async ValueTask<WorkOrderActivity> AddActivityAsync(
        WorkOrder workOrder,
        string action,
        string actor,
        string? comment,
        CancellationToken cancellationToken)
    {
        var activity = WorkOrderActivity.Create(
            ids.NewGuid(), workOrder, action, actor, comment, timeProvider.GetUtcNow());
        await store.AddWorkOrderActivityAsync(activity, cancellationToken);
        return activity;
    }

    private string CreateWorkOrderNumber(DateTimeOffset now) =>
        $"WO-{now:yyyyMMdd}-{ids.NewGuid():N}"[..20].ToUpperInvariant();
}
