using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Operations;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class IncidentOperationsEndpoints
{
    public static IEndpointRouteBuilder MapIncidentOperationsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/incident-operations").WithTags("Incident Operations");
        group.MapGet("/responder-groups", ListResponderGroupsAsync);
        group.MapPost("/responder-groups", CreateResponderGroupAsync);
        group.MapPost("/responder-groups/{id:guid}/disable", DisableResponderGroupAsync);
        group.MapGet("/policies", ListPoliciesAsync);
        group.MapPost("/policies", CreatePolicyAsync);
        group.MapPost("/policies/{id:guid}/disable", DisablePolicyAsync);
        group.MapGet("/incidents", ListIncidentsAsync);
        group.MapGet("/notifications", ListNotificationsAsync);
        group.MapPost("/notifications/{id:guid}/read", MarkNotificationReadAsync);
        group.MapGet("/work-orders", ListWorkOrdersAsync);
        group.MapGet("/work-orders/{id:guid}", async (Guid tenantId, Guid id, HttpContext context, IOperationsStore store,
            RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "work-order", id, ct);
            var order = await store.FindWorkOrderAsync(tenantId, id, ct);
            return order is null ? Results.NotFound() : Results.Ok(ToResponse(order));
        });
        group.MapPost("/work-orders", CreateWorkOrderAsync);
        group.MapGet("/work-orders/{id:guid}/activities", ListWorkOrderActivitiesAsync);
        group.MapPost("/work-orders/{id:guid}/transition", TransitionWorkOrderAsync);
        group.MapPost("/work-orders/{id:guid}/notes", AddWorkOrderNoteAsync);
        return endpoints;
    }

    private static async Task<IResult> ListResponderGroupsAsync(
        Guid tenantId,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "responder-group", cancellationToken: cancellationToken);
        return Results.Ok((await operations.ListResponderGroupsAsync(tenantId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> CreateResponderGroupAsync(
        CreateResponderGroupRequest request,
        HttpContext context,
        OperationsService operations,
        ITenantAccessStore accessStore,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsConfigure, "responder-group", cancellationToken: cancellationToken);
        foreach (var subjectId in request.MemberSubjectIds.Distinct(StringComparer.Ordinal))
        {
            var membership = await accessStore.FindMembershipAsync(request.TenantId, subjectId.Trim(), cancellationToken);
            if (membership is null || !membership.Active)
                throw new DomainRuleException("operations.group_member_not_active", "响应组成员必须是当前租户的启用成员。");
        }
        var value = await operations.CreateResponderGroupAsync(request.TenantId, request.Name, request.MemberSubjectIds, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsConfigure, "responder-group", value.Id, "响应组已创建", cancellationToken);
        return Results.Created($"/api/v1/incident-operations/responder-groups/{value.Id}", ToResponse(value));
    }

    private static async Task<IResult> DisableResponderGroupAsync(
        Guid id,
        DisableRevisionRequest request,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsConfigure, "responder-group", id, cancellationToken);
        var value = await operations.DisableResponderGroupAsync(request.TenantId, id, request.ExpectedRevision, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsConfigure, "responder-group", id, "响应组已停用", cancellationToken);
        return Results.Ok(ToResponse(value));
    }

    private static async Task<IResult> ListPoliciesAsync(
        Guid tenantId,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "escalation-policy", cancellationToken: cancellationToken);
        return Results.Ok((await operations.ListPoliciesAsync(tenantId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> CreatePolicyAsync(
        CreateEscalationPolicyRequest request,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsConfigure, "escalation-policy", cancellationToken: cancellationToken);
        var stages = request.Stages.Select(value => EscalationStage.Create(value.Level, value.ResponderGroupId, value.AfterMinutes)).ToArray();
        var value = await operations.CreatePolicyAsync(
            request.TenantId, request.Name, Parse<OperationsSeverity>(request.MinimumSeverity, "operations.policy_severity_invalid"),
            stages, request.AutoCreateWorkOrder, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsConfigure, "escalation-policy", value.Id, "告警升级策略已创建", cancellationToken);
        return Results.Created($"/api/v1/incident-operations/policies/{value.Id}", ToResponse(value));
    }

    private static async Task<IResult> DisablePolicyAsync(
        Guid id,
        DisableRevisionRequest request,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsConfigure, "escalation-policy", id, cancellationToken);
        var value = await operations.DisablePolicyAsync(request.TenantId, id, request.ExpectedRevision, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsConfigure, "escalation-policy", id, "告警升级策略已停用", cancellationToken);
        return Results.Ok(ToResponse(value));
    }

    private static async Task<IResult> ListIncidentsAsync(
        Guid tenantId,
        int? limit,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "alarm-incident", cancellationToken: cancellationToken);
        return Results.Ok((await operations.ListIncidentsAsync(tenantId, limit ?? 200, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> ListNotificationsAsync(
        Guid tenantId,
        int? limit,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "operations-notification", cancellationToken: cancellationToken);
        return Results.Ok((await operations.ListNotificationsAsync(tenantId, actor.SubjectId, limit ?? 200, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> MarkNotificationReadAsync(
        Guid id,
        TenantOperationRequest request,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsHandle, "operations-notification", id, cancellationToken);
        var value = await operations.MarkNotificationReadAsync(request.TenantId, id, actor.SubjectId, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsHandle, "operations-notification", id, "站内通知已读", cancellationToken);
        return Results.Ok(ToResponse(value));
    }

    private static async Task<IResult> ListWorkOrdersAsync(
        Guid tenantId,
        string? status,
        int? limit,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "work-order", cancellationToken: cancellationToken);
        WorkOrderStatus? parsed = string.IsNullOrWhiteSpace(status) ? null : Parse<WorkOrderStatus>(status, "operations.work_order_status_invalid");
        return Results.Ok((await operations.ListWorkOrdersAsync(tenantId, parsed, limit ?? 200, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> CreateWorkOrderAsync(
        CreateWorkOrderRequest request,
        HttpContext context,
        OperationsService operations,
        AlarmService alarms,
        ITenantAccessStore accessStore,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsHandle, "work-order", cancellationToken: cancellationToken);
        var alarm = await alarms.GetRequiredAsync(request.TenantId, request.AlarmId, cancellationToken);
        if (alarm.Status == AlarmStatus.Closed)
            throw new DomainRuleException("operations.work_order_alarm_closed", "已关闭告警不能再创建工单。");
        if (!string.IsNullOrWhiteSpace(request.AssignedTo))
        {
            var assignee = await accessStore.FindMembershipAsync(request.TenantId, request.AssignedTo.Trim(), cancellationToken);
            if (assignee is null || !assignee.Active)
                throw new DomainRuleException("operations.work_order_assignee_not_active", "工单负责人必须是当前租户的启用成员。");
        }
        var value = await operations.CreateWorkOrderAsync(
            ToSnapshot(alarm), request.Title, request.Description,
            Parse<WorkOrderPriority>(request.Priority, "operations.work_order_priority_invalid"),
            request.AssignedTo, actor.SubjectId, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsHandle, "work-order", value.Id, "告警工单已创建", cancellationToken);
        return Results.Created($"/api/v1/incident-operations/work-orders/{value.Id}", ToResponse(value));
    }

    private static async Task<IResult> ListWorkOrderActivitiesAsync(
        Guid id,
        Guid tenantId,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.OperationsRead, "work-order", id, cancellationToken);
        return Results.Ok((await operations.ListWorkOrderActivitiesAsync(tenantId, id, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> TransitionWorkOrderAsync(
        Guid id,
        TransitionWorkOrderRequest request,
        HttpContext context,
        OperationsService operations,
        AlarmService alarms,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsHandle, "work-order", id, cancellationToken);
        if (string.Equals(request.Action, "verify", StringComparison.OrdinalIgnoreCase))
        {
            var current = (await operations.ListWorkOrdersAsync(request.TenantId, null, 1000, cancellationToken)).SingleOrDefault(value => value.Id == id)
                ?? throw new ResourceNotFoundException("operations.work_order_not_found", "工单不存在。");
            var alarm = await alarms.GetRequiredAsync(request.TenantId, current.AlarmId, cancellationToken);
            if (alarm.Status != AlarmStatus.Recovered)
                throw new DomainRuleException("operations.work_order_alarm_not_recovered", "设备恢复后才能验证关闭工单和告警。");
        }
        var value = await operations.TransitionWorkOrderAsync(request.TenantId, id, request.Action, actor.SubjectId, request.Comment, cancellationToken);
        if (string.Equals(request.Action, "verify", StringComparison.OrdinalIgnoreCase))
            await alarms.CloseAsync(request.TenantId, value.AlarmId, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsHandle, "work-order", id, $"工单操作：{request.Action}", cancellationToken);
        return Results.Ok(ToResponse(value));
    }

    private static async Task<IResult> AddWorkOrderNoteAsync(
        Guid id,
        WorkOrderNoteRequest request,
        HttpContext context,
        OperationsService operations,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.OperationsHandle, "work-order", id, cancellationToken);
        var value = await operations.AddWorkOrderNoteAsync(request.TenantId, id, actor.SubjectId, request.Comment, cancellationToken);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.OperationsHandle, "work-order-activity", value.Id, "工单备注已添加", cancellationToken);
        return Results.Ok(ToResponse(value));
    }

    private static AlarmOperationalSnapshot ToSnapshot(Alarm alarm) => new(
        alarm.TenantId, alarm.Id, alarm.DeviceId,
        alarm.Severity switch
        {
            AlarmSeverity.Critical => OperationsSeverity.Critical,
            AlarmSeverity.Warning => OperationsSeverity.Warning,
            _ => OperationsSeverity.Info,
        },
        alarm.AlarmType, alarm.Message, alarm.CorrelationId,
        alarm.FirstOccurredAt, alarm.LastOccurredAt,
        alarm.Status switch
        {
            AlarmStatus.Active => AlarmLifecycleState.Active,
            AlarmStatus.Acknowledged => AlarmLifecycleState.Acknowledged,
            AlarmStatus.Recovered => AlarmLifecycleState.Recovered,
            AlarmStatus.Closed => AlarmLifecycleState.Closed,
            _ => throw new ArgumentOutOfRangeException(nameof(alarm)),
        }, alarm.AcknowledgedBy);

    private static object ToResponse(ResponderGroup value) => new
    {
        value.Id,
        value.TenantId,
        value.Name,
        value.MemberSubjectIds,
        value.Enabled,
        value.CreatedAt,
        value.UpdatedAt,
        value.Revision,
    };

    private static object ToResponse(AlarmEscalationPolicy value) => new
    {
        value.Id,
        value.TenantId,
        value.Name,
        minimumSeverity = value.MinimumSeverity.ToString(),
        stages = value.Stages.Select(stage => new { stage.Level, stage.ResponderGroupId, stage.AfterMinutes }),
        value.AutoCreateWorkOrder,
        value.Enabled,
        value.CreatedAt,
        value.UpdatedAt,
        value.Revision,
    };

    private static object ToResponse(AlarmIncident value) => new
    {
        value.Id,
        value.TenantId,
        value.AlarmId,
        value.DeviceId,
        value.PolicyId,
        severity = value.Severity.ToString(),
        status = value.Status.ToString(),
        value.AlarmType,
        value.Summary,
        value.CorrelationId,
        value.CurrentStage,
        value.FirstOccurredAt,
        value.LastOccurredAt,
        value.NextEscalationAt,
        value.AcknowledgedAt,
        value.AcknowledgedBy,
        value.RecoveredAt,
        value.ClosedAt,
        value.WorkOrderId,
        value.Revision,
    };

    private static object ToResponse(OperationsNotification value) => new
    {
        value.Id,
        value.TenantId,
        value.IncidentId,
        value.AlarmId,
        value.ResponderGroupId,
        value.RecipientSubjectId,
        value.Stage,
        value.Title,
        value.Body,
        value.CreatedAt,
        value.DeliveredAt,
        value.ReadAt,
    };

    private static object ToResponse(WorkOrder value) => new
    {
        value.Id,
        value.TenantId,
        value.AlarmId,
        value.IncidentId,
        value.Number,
        value.Title,
        value.Description,
        priority = value.Priority.ToString(),
        status = value.Status.ToString(),
        value.AssignedTo,
        value.CreatedBy,
        value.CreatedAt,
        value.UpdatedAt,
        value.AcceptedAt,
        value.StartedAt,
        value.VerificationRequestedAt,
        value.ClosedAt,
        value.Resolution,
        value.Revision,
    };

    private static object ToResponse(WorkOrderActivity value) => new
    {
        value.Id,
        value.TenantId,
        value.WorkOrderId,
        value.Action,
        value.Actor,
        value.Comment,
        status = value.Status.ToString(),
        value.CreatedAt,
    };

    private static T Parse<T>(string value, string code) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new DomainRuleException(code, $"无效的 {typeof(T).Name}。 ");
}

internal sealed record CreateResponderGroupRequest(Guid TenantId, string Name, IReadOnlyList<string> MemberSubjectIds);
internal sealed record DisableRevisionRequest(Guid TenantId, long ExpectedRevision);
internal sealed record EscalationStageRequest(int Level, Guid ResponderGroupId, int AfterMinutes);
internal sealed record CreateEscalationPolicyRequest(Guid TenantId, string Name, string MinimumSeverity, IReadOnlyList<EscalationStageRequest> Stages, bool AutoCreateWorkOrder);
internal sealed record TenantOperationRequest(Guid TenantId);
internal sealed record CreateWorkOrderRequest(Guid TenantId, Guid AlarmId, string Title, string Description, string Priority, string? AssignedTo);
internal sealed record TransitionWorkOrderRequest(Guid TenantId, string Action, string? Comment);
internal sealed record WorkOrderNoteRequest(Guid TenantId, string Comment);
