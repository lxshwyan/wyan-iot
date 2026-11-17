using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Operations;

public enum OperationsSeverity { Info = 1, Warning = 2, Critical = 3 }
public enum IncidentStatus { Escalating = 1, Acknowledged = 2, Recovered = 3, Closed = 4, Exhausted = 5 }
public enum WorkOrderPriority { Low = 1, Normal = 2, High = 3, Urgent = 4 }
public enum WorkOrderStatus { Open = 1, Accepted = 2, InProgress = 3, PendingVerification = 4, Closed = 5, Cancelled = 6 }

public sealed record ResponderGroup(
    Guid Id,
    Guid TenantId,
    string Name,
    IReadOnlyList<string> MemberSubjectIds,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static ResponderGroup Create(
        Guid id,
        Guid tenantId,
        string name,
        IEnumerable<string> memberSubjectIds,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new DomainRuleException("operations.group_identifier_required", "响应组和租户标识不能为空。");
        var normalizedName = NormalizeRequired(name, 128, "operations.group_name_invalid", "响应组名称");
        var members = memberSubjectIds
            .Select(value => NormalizeRequired(value, 200, "operations.group_member_invalid", "响应成员"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (members.Length is < 1 or > 50)
            throw new DomainRuleException("operations.group_members_invalid", "响应组必须包含 1 到 50 名成员。");
        return new ResponderGroup(id, tenantId, normalizedName, members, true, now, now, 1);
    }

    public ResponderGroup Disable(DateTimeOffset now) => Enabled
        ? this with { Enabled = false, UpdatedAt = now, Revision = Revision + 1 }
        : this;

    internal static string NormalizeRequired(string? value, int maximum, string code, string label)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 || normalized.Length > maximum)
            throw new DomainRuleException(code, $"{label}长度必须在 1 到 {maximum} 个字符之间。");
        return normalized;
    }

    internal static string? NormalizeOptional(string? value, int maximum, string code, string label)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized)) return null;
        if (normalized.Length > maximum)
            throw new DomainRuleException(code, $"{label}不能超过 {maximum} 个字符。");
        return normalized;
    }
}

public sealed record EscalationStage(int Level, Guid ResponderGroupId, int AfterMinutes)
{
    public static EscalationStage Create(int level, Guid responderGroupId, int afterMinutes)
    {
        if (level is < 1 or > 3 || responderGroupId == Guid.Empty || afterMinutes is < 0 or > 1440)
            throw new DomainRuleException("operations.stage_invalid", "升级阶段必须为 1 到 3 级、关联响应组，且延时不超过 24 小时。");
        return new EscalationStage(level, responderGroupId, afterMinutes);
    }
}

public sealed record AlarmEscalationPolicy(
    Guid Id,
    Guid TenantId,
    string Name,
    OperationsSeverity MinimumSeverity,
    IReadOnlyList<EscalationStage> Stages,
    bool AutoCreateWorkOrder,
    bool Enabled,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static AlarmEscalationPolicy Create(
        Guid id,
        Guid tenantId,
        string name,
        OperationsSeverity minimumSeverity,
        IEnumerable<EscalationStage> stages,
        bool autoCreateWorkOrder,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new DomainRuleException("operations.policy_identifier_required", "升级策略和租户标识不能为空。");
        if (!Enum.IsDefined(minimumSeverity))
            throw new DomainRuleException("operations.policy_severity_invalid", "升级策略的最低级别无效。");
        var ordered = stages.OrderBy(stage => stage.Level).ToArray();
        if (ordered.Length is < 1 or > 3
            || ordered[0].Level != 1
            || ordered[0].AfterMinutes != 0
            || ordered.Select((stage, index) => stage.Level == index + 1).Any(valid => !valid)
            || ordered.Zip(ordered.Skip(1), (left, right) => right.AfterMinutes > left.AfterMinutes).Any(valid => !valid)
            || ordered.Select(stage => stage.ResponderGroupId).Distinct().Count() != ordered.Length)
        {
            throw new DomainRuleException(
                "operations.policy_stages_invalid",
                "策略必须包含 1 到 3 个连续阶段；第一级立即通知，后续延时严格递增且响应组不能重复。");
        }
        return new AlarmEscalationPolicy(
            id, tenantId,
            ResponderGroup.NormalizeRequired(name, 128, "operations.policy_name_invalid", "升级策略名称"),
            minimumSeverity, ordered, autoCreateWorkOrder, true, now, now, 1);
    }

    public AlarmEscalationPolicy Disable(DateTimeOffset now) => Enabled
        ? this with { Enabled = false, UpdatedAt = now, Revision = Revision + 1 }
        : this;
}

public sealed record AlarmIncident(
    Guid Id,
    Guid TenantId,
    Guid AlarmId,
    Guid DeviceId,
    Guid PolicyId,
    OperationsSeverity Severity,
    string AlarmType,
    string Summary,
    string CorrelationId,
    IncidentStatus Status,
    int CurrentStage,
    DateTimeOffset FirstOccurredAt,
    DateTimeOffset LastOccurredAt,
    DateTimeOffset? NextEscalationAt,
    DateTimeOffset? AcknowledgedAt,
    string? AcknowledgedBy,
    DateTimeOffset? RecoveredAt,
    DateTimeOffset? ClosedAt,
    Guid? WorkOrderId,
    long Revision)
{
    public static AlarmIncident Create(
        Guid id,
        Guid tenantId,
        Guid alarmId,
        Guid deviceId,
        AlarmEscalationPolicy policy,
        OperationsSeverity severity,
        string alarmType,
        string summary,
        string correlationId,
        DateTimeOffset occurredAt)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || alarmId == Guid.Empty || deviceId == Guid.Empty || policy.TenantId != tenantId)
            throw new DomainRuleException("operations.incident_identifier_invalid", "告警事件标识或租户边界无效。");
        DateTimeOffset? next = policy.Stages.Count > 1
            ? occurredAt.AddMinutes(policy.Stages[1].AfterMinutes)
            : null;
        return new AlarmIncident(
            id, tenantId, alarmId, deviceId, policy.Id, severity,
            ResponderGroup.NormalizeRequired(alarmType, 128, "operations.incident_type_invalid", "告警类型"),
            ResponderGroup.NormalizeRequired(summary, 500, "operations.incident_summary_invalid", "告警摘要"),
            ResponderGroup.NormalizeRequired(correlationId, 200, "operations.incident_correlation_invalid", "关联标识"),
            IncidentStatus.Escalating, 1, occurredAt, occurredAt, next,
            null, null, null, null, null, 1);
    }

    public AlarmIncident Refresh(string summary, string correlationId, DateTimeOffset occurredAt) => this with
    {
        Summary = ResponderGroup.NormalizeRequired(summary, 500, "operations.incident_summary_invalid", "告警摘要"),
        CorrelationId = ResponderGroup.NormalizeRequired(correlationId, 200, "operations.incident_correlation_invalid", "关联标识"),
        LastOccurredAt = occurredAt,
        Revision = Revision + 1,
    };

    public AlarmIncident Escalate(int stage, DateTimeOffset? nextAt) => Status == IncidentStatus.Escalating && stage == CurrentStage + 1
        ? this with { CurrentStage = stage, NextEscalationAt = nextAt, Revision = Revision + 1 }
        : throw new DomainRuleException("operations.incident_escalation_invalid", "告警事件当前不能进入该升级阶段。");

    public AlarmIncident Exhaust() => Status == IncidentStatus.Escalating
        ? this with { Status = IncidentStatus.Exhausted, NextEscalationAt = null, Revision = Revision + 1 }
        : this;

    public AlarmIncident Acknowledge(string actor, DateTimeOffset now) => Status is IncidentStatus.Escalating or IncidentStatus.Exhausted
        ? this with
        {
            Status = IncidentStatus.Acknowledged,
            NextEscalationAt = null,
            AcknowledgedAt = now,
            AcknowledgedBy = ResponderGroup.NormalizeRequired(actor, 200, "operations.actor_invalid", "处理人"),
            Revision = Revision + 1,
        }
        : this;

    public AlarmIncident Recover(DateTimeOffset now) => Status is IncidentStatus.Closed or IncidentStatus.Recovered
        ? this
        : this with { Status = IncidentStatus.Recovered, NextEscalationAt = null, RecoveredAt = now, Revision = Revision + 1 };

    public AlarmIncident Close(DateTimeOffset now) => Status == IncidentStatus.Recovered
        ? this with { Status = IncidentStatus.Closed, ClosedAt = now, Revision = Revision + 1 }
        : throw new DomainRuleException("operations.incident_close_invalid", "只有已恢复的告警事件可以关闭。");

    public AlarmIncident LinkWorkOrder(Guid workOrderId) => WorkOrderId is null
        ? this with { WorkOrderId = workOrderId, Revision = Revision + 1 }
        : this;
}

public sealed record OperationsNotification(
    Guid Id,
    Guid TenantId,
    Guid IncidentId,
    Guid AlarmId,
    Guid ResponderGroupId,
    string RecipientSubjectId,
    int Stage,
    string Title,
    string Body,
    string DeduplicationKey,
    DateTimeOffset CreatedAt,
    DateTimeOffset DeliveredAt,
    DateTimeOffset? ReadAt)
{
    public static OperationsNotification Create(
        Guid id,
        AlarmIncident incident,
        Guid responderGroupId,
        string recipientSubjectId,
        int stage,
        DateTimeOffset now)
    {
        var recipient = ResponderGroup.NormalizeRequired(recipientSubjectId, 200, "operations.notification_recipient_invalid", "通知接收人");
        return new OperationsNotification(
            id, incident.TenantId, incident.Id, incident.AlarmId, responderGroupId, recipient, stage,
            $"{incident.Severity} · {incident.AlarmType}", incident.Summary,
            $"{incident.Id:N}:{stage}:{recipient}", now, now, null);
    }

    public OperationsNotification MarkRead(DateTimeOffset now) => ReadAt is null ? this with { ReadAt = now } : this;
}

public sealed record WorkOrder(
    Guid Id,
    Guid TenantId,
    Guid AlarmId,
    Guid? IncidentId,
    string Number,
    string Title,
    string Description,
    WorkOrderPriority Priority,
    WorkOrderStatus Status,
    string? AssignedTo,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? VerificationRequestedAt,
    DateTimeOffset? ClosedAt,
    string? Resolution,
    long Revision)
{
    public static WorkOrder Create(
        Guid id,
        Guid tenantId,
        Guid alarmId,
        Guid? incidentId,
        string number,
        string title,
        string description,
        WorkOrderPriority priority,
        string? assignedTo,
        string createdBy,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || alarmId == Guid.Empty || !Enum.IsDefined(priority))
            throw new DomainRuleException("operations.work_order_invalid", "工单标识、租户、告警或优先级无效。");
        return new WorkOrder(
            id, tenantId, alarmId, incidentId,
            ResponderGroup.NormalizeRequired(number, 32, "operations.work_order_number_invalid", "工单编号"),
            ResponderGroup.NormalizeRequired(title, 160, "operations.work_order_title_invalid", "工单标题"),
            ResponderGroup.NormalizeRequired(description, 2000, "operations.work_order_description_invalid", "工单说明"),
            priority, WorkOrderStatus.Open,
            ResponderGroup.NormalizeOptional(assignedTo, 200, "operations.work_order_assignee_invalid", "工单负责人"),
            ResponderGroup.NormalizeRequired(createdBy, 200, "operations.actor_invalid", "创建人"),
            now, now, null, null, null, null, null, 1);
    }

    public WorkOrder Accept(string actor, DateTimeOffset now)
    {
        EnsureStatus(WorkOrderStatus.Open, "operations.work_order_accept_invalid", "只有待受理工单可以受理。");
        var normalizedActor = ResponderGroup.NormalizeRequired(actor, 200, "operations.actor_invalid", "处理人");
        if (AssignedTo is not null && !string.Equals(AssignedTo, normalizedActor, StringComparison.Ordinal))
            throw new DomainRuleException("operations.work_order_assignee_mismatch", "该工单已指派给其他人员。");
        return this with { Status = WorkOrderStatus.Accepted, AssignedTo = normalizedActor, AcceptedAt = now, UpdatedAt = now, Revision = Revision + 1 };
    }

    public WorkOrder Start(string actor, DateTimeOffset now)
    {
        EnsureAssignee(actor);
        EnsureStatus(WorkOrderStatus.Accepted, "operations.work_order_start_invalid", "只有已受理工单可以开始处理。");
        return this with { Status = WorkOrderStatus.InProgress, StartedAt = now, UpdatedAt = now, Revision = Revision + 1 };
    }

    public WorkOrder RequestVerification(string actor, string resolution, DateTimeOffset now)
    {
        EnsureAssignee(actor);
        EnsureStatus(WorkOrderStatus.InProgress, "operations.work_order_verify_request_invalid", "只有处理中工单可以提交验证。");
        return this with
        {
            Status = WorkOrderStatus.PendingVerification,
            Resolution = ResponderGroup.NormalizeRequired(resolution, 2000, "operations.work_order_resolution_invalid", "处理结果"),
            VerificationRequestedAt = now,
            UpdatedAt = now,
            Revision = Revision + 1,
        };
    }

    public WorkOrder VerifyAndClose(DateTimeOffset now)
    {
        EnsureStatus(WorkOrderStatus.PendingVerification, "operations.work_order_close_invalid", "只有待验证工单可以验证关闭。");
        return this with { Status = WorkOrderStatus.Closed, ClosedAt = now, UpdatedAt = now, Revision = Revision + 1 };
    }

    public WorkOrder Reopen(string reason, DateTimeOffset now)
    {
        if (Status is not (WorkOrderStatus.PendingVerification or WorkOrderStatus.Closed))
            throw new DomainRuleException("operations.work_order_reopen_invalid", "只有待验证或已关闭工单可以重开。");
        return this with
        {
            Status = WorkOrderStatus.InProgress,
            Resolution = ResponderGroup.NormalizeRequired(reason, 2000, "operations.work_order_reopen_reason_invalid", "重开原因"),
            ClosedAt = null,
            VerificationRequestedAt = null,
            UpdatedAt = now,
            Revision = Revision + 1,
        };
    }

    public WorkOrder Cancel(DateTimeOffset now)
    {
        if (Status is WorkOrderStatus.Closed or WorkOrderStatus.Cancelled)
            throw new DomainRuleException("operations.work_order_cancel_invalid", "已结束工单不能取消。");
        return this with { Status = WorkOrderStatus.Cancelled, UpdatedAt = now, Revision = Revision + 1 };
    }

    private void EnsureAssignee(string actor)
    {
        if (!string.Equals(AssignedTo, actor?.Trim(), StringComparison.Ordinal))
            throw new DomainRuleException("operations.work_order_assignee_mismatch", "只有当前负责人可以执行该工单步骤。");
    }

    private void EnsureStatus(WorkOrderStatus expected, string code, string message)
    {
        if (Status != expected) throw new DomainRuleException(code, message);
    }
}

public sealed record WorkOrderActivity(
    Guid Id,
    Guid TenantId,
    Guid WorkOrderId,
    string Action,
    string Actor,
    string? Comment,
    WorkOrderStatus Status,
    DateTimeOffset CreatedAt)
{
    public static WorkOrderActivity Create(
        Guid id,
        WorkOrder workOrder,
        string action,
        string actor,
        string? comment,
        DateTimeOffset now) => new(
            id, workOrder.TenantId, workOrder.Id,
            ResponderGroup.NormalizeRequired(action, 64, "operations.activity_action_invalid", "工单动作"),
            ResponderGroup.NormalizeRequired(actor, 200, "operations.actor_invalid", "操作人"),
            ResponderGroup.NormalizeOptional(comment, 2000, "operations.activity_comment_invalid", "工单备注"),
            workOrder.Status, now);
}
