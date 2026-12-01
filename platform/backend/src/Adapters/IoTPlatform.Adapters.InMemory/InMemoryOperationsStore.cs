using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Operations;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryOperationsStore : IOperationsStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, ResponderGroup> _groups = [];
    private readonly Dictionary<Guid, AlarmEscalationPolicy> _policies = [];
    private readonly Dictionary<Guid, AlarmIncident> _incidents = [];
    private readonly Dictionary<Guid, OperationsNotification> _notifications = [];
    private readonly Dictionary<Guid, WorkOrder> _workOrders = [];
    private readonly Dictionary<Guid, WorkOrderActivity> _activities = [];

    public ValueTask<IReadOnlyDictionary<Guid, AlarmProcessingLink>> GetAlarmLinksAsync(Guid tenantId, IReadOnlySet<Guid> alarmIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var incidents = _incidents.Values.Where(i => i.TenantId == tenantId && alarmIds.Contains(i.AlarmId)).ToDictionary(i => i.AlarmId);
            var orders = _workOrders.Values.Where(w => w.TenantId == tenantId && alarmIds.Contains(w.AlarmId)).ToDictionary(w => w.AlarmId);
            var links = alarmIds.ToDictionary(id => id, id =>
            {
                var incident = incidents.GetValueOrDefault(id);
                var order = orders.GetValueOrDefault(id);
                return new AlarmProcessingLink(incident?.Id, incident?.Status, incident?.CurrentStage, incident?.NextEscalationAt, order?.Id, order?.Number);
            });
            return ValueTask.FromResult<IReadOnlyDictionary<Guid, AlarmProcessingLink>>(links);
        }
    }

    public ValueTask AddResponderGroupAsync(ResponderGroup group, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_groups.Values.Any(value => value.TenantId == group.TenantId
                && string.Equals(value.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
                throw new DomainRuleException("operations.group_name_duplicate", "同一租户内的响应组名称不能重复。");
            _groups.Add(group.Id, group);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<ResponderGroup?> FindResponderGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _groups.GetValueOrDefault(groupId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask<IReadOnlyList<ResponderGroup>> ListResponderGroupsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<ResponderGroup>>(_groups.Values
            .Where(value => value.TenantId == tenantId).OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public ValueTask UpdateResponderGroupAsync(ResponderGroup group, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _groups.GetValueOrDefault(group.Id);
            EnsureRevision(current?.TenantId == group.TenantId ? current?.Revision : null, expectedRevision, "operations.group_revision_conflict", "响应组已被其他操作修改，请刷新后重试。");
            _groups[group.Id] = group;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask AddPolicyAsync(AlarmEscalationPolicy policy, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_policies.Values.Any(value => value.TenantId == policy.TenantId
                && string.Equals(value.Name, policy.Name, StringComparison.OrdinalIgnoreCase)))
                throw new DomainRuleException("operations.policy_name_duplicate", "同一租户内的升级策略名称不能重复。");
            _policies.Add(policy.Id, policy);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<AlarmEscalationPolicy?> FindPolicyAsync(Guid tenantId, Guid policyId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _policies.GetValueOrDefault(policyId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListPoliciesAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AlarmEscalationPolicy>>(_policies.Values
            .Where(value => value.TenantId == tenantId).OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    public ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListEnabledPoliciesAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AlarmEscalationPolicy>>(_policies.Values
            .Where(value => value.TenantId == tenantId && value.Enabled).OrderBy(value => value.CreatedAt).ToArray());
    }

    public ValueTask UpdatePolicyAsync(AlarmEscalationPolicy policy, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _policies.GetValueOrDefault(policy.Id);
            EnsureRevision(current?.TenantId == policy.TenantId ? current?.Revision : null, expectedRevision, "operations.policy_revision_conflict", "升级策略已被其他操作修改，请刷新后重试。");
            _policies[policy.Id] = policy;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> TryAddIncidentAsync(AlarmIncident incident, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_incidents.Values.Any(value => value.TenantId == incident.TenantId && value.AlarmId == incident.AlarmId))
                return ValueTask.FromResult(false);
            _incidents.Add(incident.Id, incident);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<AlarmIncident?> FindIncidentByAlarmAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_incidents.Values.SingleOrDefault(value => value.TenantId == tenantId && value.AlarmId == alarmId));
    }

    public ValueTask<IReadOnlyList<AlarmIncident>> ListIncidentsAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AlarmIncident>>(_incidents.Values
            .Where(value => value.TenantId == tenantId).OrderByDescending(value => value.LastOccurredAt).Take(limit).ToArray());
    }

    public ValueTask<IReadOnlyList<AlarmIncident>> ListDueIncidentsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AlarmIncident>>(_incidents.Values
            .Where(value => value.Status == IncidentStatus.Escalating && value.NextEscalationAt <= now)
            .OrderBy(value => value.NextEscalationAt).Take(limit).ToArray());
    }

    public ValueTask UpdateIncidentAsync(AlarmIncident incident, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _incidents.GetValueOrDefault(incident.Id);
            EnsureRevision(current?.TenantId == incident.TenantId ? current?.Revision : null, expectedRevision, "operations.incident_revision_conflict", "告警事件已被其他操作修改。");
            _incidents[incident.Id] = incident;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> TryAddNotificationAsync(OperationsNotification notification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_notifications.Values.Any(value => string.Equals(value.DeduplicationKey, notification.DeduplicationKey, StringComparison.Ordinal)))
                return ValueTask.FromResult(false);
            _notifications.Add(notification.Id, notification);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<OperationsNotification?> FindNotificationAsync(Guid tenantId, Guid notificationId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _notifications.GetValueOrDefault(notificationId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask<IReadOnlyList<OperationsNotification>> ListNotificationsAsync(Guid tenantId, string recipientSubjectId, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<OperationsNotification>>(_notifications.Values
            .Where(value => value.TenantId == tenantId && string.Equals(value.RecipientSubjectId, recipientSubjectId, StringComparison.Ordinal))
            .OrderByDescending(value => value.CreatedAt).Take(limit).ToArray());
    }

    public ValueTask UpdateNotificationAsync(OperationsNotification notification, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_notifications.ContainsKey(notification.Id))
                throw new ResourceNotFoundException("operations.notification_not_found", "通知不存在。");
            _notifications[notification.Id] = notification;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask AddWorkOrderAsync(WorkOrder workOrder, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_workOrders.Values.Any(value => value.TenantId == workOrder.TenantId && value.AlarmId == workOrder.AlarmId))
                throw new DomainRuleException("operations.work_order_alarm_duplicate", "该告警已经关联工单。");
            _workOrders.Add(workOrder.Id, workOrder);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<WorkOrder?> FindWorkOrderAsync(Guid tenantId, Guid workOrderId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var value = _workOrders.GetValueOrDefault(workOrderId);
            return ValueTask.FromResult(value?.TenantId == tenantId ? value : null);
        }
    }

    public ValueTask<WorkOrder?> FindWorkOrderByAlarmAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_workOrders.Values.SingleOrDefault(value => value.TenantId == tenantId && value.AlarmId == alarmId));
    }

    public ValueTask<IReadOnlyList<WorkOrder>> ListWorkOrdersAsync(Guid tenantId, WorkOrderStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<WorkOrder>>(_workOrders.Values
            .Where(value => value.TenantId == tenantId && (status is null || value.Status == status))
            .OrderByDescending(value => value.UpdatedAt).Take(limit).ToArray());
    }

    public ValueTask UpdateWorkOrderAsync(WorkOrder workOrder, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _workOrders.GetValueOrDefault(workOrder.Id);
            EnsureRevision(current?.TenantId == workOrder.TenantId ? current?.Revision : null, expectedRevision, "operations.work_order_revision_conflict", "工单已被其他操作修改，请刷新后重试。");
            _workOrders[workOrder.Id] = workOrder;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask AddWorkOrderActivityAsync(WorkOrderActivity activity, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _activities.Add(activity.Id, activity);
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<WorkOrderActivity>> ListWorkOrderActivitiesAsync(Guid tenantId, Guid workOrderId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<WorkOrderActivity>>(_activities.Values
            .Where(value => value.TenantId == tenantId && value.WorkOrderId == workOrderId).OrderBy(value => value.CreatedAt).ToArray());
    }

    private static void EnsureRevision(long? actual, long expected, string code, string message)
    {
        if (actual is null) throw new ResourceNotFoundException(code.Replace("revision_conflict", "not_found", StringComparison.Ordinal), message);
        if (actual != expected) throw new DomainRuleException(code, message);
    }
}
