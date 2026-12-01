using IoTPlatform.BuildingBlocks.Contracts.Rules;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Operations;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class RuleEndpoints
{
    public static IEndpointRouteBuilder MapRuleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var rules = endpoints.MapGroup("/api/v1/rules").WithTags("Rules");
        rules.MapGet("/", ListRulesAsync);
        rules.MapPost("/", CreateRuleAsync);
        rules.MapPost("/{id:guid}/publish", PublishRuleAsync);
        rules.MapPost("/{id:guid}/rollback", RollbackRuleAsync);
        rules.MapPost("/{id:guid}/deprecate", async (
            Guid id, Guid tenantId, HttpContext context, RuleService service, RequestSecurityService security, CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, "rule", id, cancellationToken);
            var rule = await service.DeprecateAsync(tenantId, id, cancellationToken);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.RulesManage, "rule", id, "rule deprecated", cancellationToken);
            return Results.Ok(ToResponse(rule));
        }).WithName("DeprecateRule");
        rules.MapPost("/{id:guid}/preview", async (
            Guid id, Guid tenantId, PreviewRuleRequest request, HttpContext context,
            RuleService service, RequestSecurityService security, CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, "rule", id, cancellationToken);
            var rule = await service.GetRequiredAsync(tenantId, id, cancellationToken);
            if (request.Values is null || request.Values.Count > 8) throw new DomainRuleException("rule.preview_invalid", "最多试算 8 个点位。");
            var result = rule.Condition.Evaluate(request.Values)
                ?? throw new DomainRuleException("rule.preview_values_invalid", "请为规则中的每个点位填写有效数值。");
            return Results.Ok(new
            {
                result.Matches,
                result.Recovered,
                rule.Condition.RequiredSamples,
                rule.Condition.DurationSeconds,
                rule.Condition.MaximumSampleGapSeconds,
                executesActions = false
            });
        }).WithName("PreviewRuleCondition");

        var alarms = endpoints.MapGroup("/api/v1/alarms").WithTags("Alarms");
        alarms.MapGet("/", ListAlarmsAsync);
        alarms.MapGet("/{id:guid}", async (Guid id, Guid tenantId, bool? includeOperations, HttpContext context, IAlarmStore store, IOperationsStore operations, TenantAccessService access, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.AlarmsRead, "alarm", id, ct);
            var alarm = await store.FindAsync(tenantId, id, ct) ?? throw new IoTPlatform.BuildingBlocks.Application.ResourceNotFoundException("alarm.not_found", "告警不存在。");
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", alarm.DeviceId, ct);
            return Results.Ok((await AlarmRowsAsync([alarm], tenantId, includeOperations, operations, access, actor, ct)).Single());
        });
        alarms.MapPost("/{id:guid}/resolve-scene", async (Guid id, Guid tenantId, AcknowledgeAlarmRequest request, HttpContext context, SceneService scenes, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.AlarmsManage, "alarm", id, ct);
            var alarm = await scenes.ResolveAlarmAsync(tenantId, id, request.Comment ?? "", actor, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.AlarmsManage, "alarm", id, request.Comment, ct);
            return Results.Ok(ToResponse(alarm));
        });
        alarms.MapGet("/query", async (Guid tenantId, string? status, string? search, string? cursor, int? limit, Guid? groupId, bool? includeOperations, IOperationsStore operations,
            HttpContext context, IAlarmStore store, DeviceService devices, IoTPlatform.Modules.Fleet.FleetService fleet,
            TenantAccessService access, RequestSecurityService security, CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.AlarmsRead, "alarm", cancellationToken: cancellationToken);
            var denied = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.AlarmsRead, "alarm", cancellationToken);
            var deniedDevices = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", cancellationToken);
            var allowed = (await devices.ListAsync(tenantId, cancellationToken)).Where(device => !deniedDevices.Contains(device.Id)).Select(device => device.Id).ToHashSet();
            if (groupId is Guid scope) allowed.IntersectWith(await fleet.ResolveDeviceIdsAsync(tenantId, scope, true, cancellationToken));
            var offset = IoTPlatform.BuildingBlocks.Application.OffsetCursor.Decode(cursor);
            var size = Math.Clamp(limit ?? 200, 1, 500);
            var page = await store.QueryAsync(tenantId, allowed, false, offset, size, cancellationToken,
                new(string.IsNullOrWhiteSpace(status) ? null : Parse<AlarmStatus>(status, "alarm.status_invalid"), search, denied));
            var more = offset + page.Items.Count < page.Total;
            return Results.Ok(new
            {
                items = await AlarmRowsAsync(page.Items, tenantId, includeOperations, operations, access, actor, cancellationToken),
                total = page.Total,
                hasMore = more,
                nextCursor = more ? IoTPlatform.BuildingBlocks.Application.OffsetCursor.Encode(offset + size) : null
            });
        });
        alarms.MapPost("/{id:guid}/acknowledge", AcknowledgeAlarmAsync);
        alarms.MapPost("/{id:guid}/close", CloseAlarmAsync);
        return endpoints;
    }

    private static async Task<IResult> ListRulesAsync(
        Guid tenantId, HttpContext context, RuleService rules, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, "rule", cancellationToken: cancellationToken);
        return Results.Ok((await rules.ListAsync(tenantId, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> CreateRuleAsync(
        CreateRuleRequest request,
        HttpContext context,
        RuleService rules,
        DeviceService devices,
        ProductProfileService profiles,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.RulesManage, "rule", cancellationToken: cancellationToken);
        if (request.SourceRuleId is Guid sourceId)
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.RulesManage, "rule", sourceId, cancellationToken);
        var sourceDevice = await devices.GetRequiredAsync(request.TenantId, request.Condition.DeviceId, cancellationToken);
        await security.AuthorizeAsync(context, request.TenantId, PlatformActions.TelemetryRead, "device", sourceDevice.Id, cancellationToken);
        var sourceProfile = await profiles.GetRequiredAsync(request.TenantId, sourceDevice.ProductProfileId, cancellationToken);
        var sourcePoint = sourceProfile.Properties.FirstOrDefault(point =>
            string.Equals(point.PointId, request.Condition.PointId, StringComparison.Ordinal));
        if (sourcePoint is null)
        {
            throw new DomainRuleException("rule.point_not_found", "监测点位不属于所选设备的产品模型。");
        }

        if (sourcePoint.DataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal))
        {
            throw new DomainRuleException("rule.point_not_numeric", "阈值规则只能使用整数或小数点位。");
        }

        if (sourcePoint.Minimum is { } minimum && request.Condition.Threshold < minimum
            || sourcePoint.Maximum is { } maximum && request.Condition.Threshold > maximum)
        {
            throw new DomainRuleException("rule.threshold_out_of_range", "规则阈值超出产品模型声明的点位范围。");
        }

        var condition = RuleCondition.Create(sourceDevice.Id, request.Condition.PointId,
            Parse<RuleComparison>(request.Condition.Operator, "rule.operator_invalid"), request.Condition.Threshold, request.Condition.RequiredSamples,
            request.Condition.DurationSeconds, request.Condition.RecoveryThreshold,
            request.Condition.AdditionalConditions?.Select(item => new RulePredicate(item.PointId, Parse<RuleComparison>(item.Operator, "rule.operator_invalid"), item.Threshold)).ToArray(),
            Parse<RuleMatchMode>(request.Condition.MatchMode, "rule.match_mode_invalid"), request.Condition.MaximumSampleGapSeconds);
        foreach (var predicate in (condition.AdditionalConditions ?? []).Concat(condition.RecoveryThreshold is { } recovery ? [new RulePredicate(condition.PointId, condition.Operator, recovery)] : []))
        {
            var point = sourceProfile.Properties.FirstOrDefault(item => item.PointId == predicate.PointId);
            if (point is null || point.DataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal))
                throw new DomainRuleException("rule.point_not_numeric", "附加条件必须选择同一设备的数值点位。");
            if (point.Minimum is { } min && predicate.Threshold < min || point.Maximum is { } max && predicate.Threshold > max)
                throw new DomainRuleException("rule.threshold_out_of_range", "附加条件或恢复值超出物模型范围。");
        }
        RuleLinkage? linkage = null;
        if (request.Linkage is not null)
        {
            var targetDevice = await devices.GetRequiredAsync(request.TenantId, request.Linkage.DeviceId, cancellationToken);
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.CommandsExecute, "device", targetDevice.Id, cancellationToken);
            var targetProfile = await profiles.GetRequiredAsync(request.TenantId, targetDevice.ProductProfileId, cancellationToken);
            var targetCommand = targetProfile.Functions.FirstOrDefault(function =>
                string.Equals(function.FunctionId, request.Linkage.CommandType, StringComparison.Ordinal));
            if (targetCommand is null)
            {
                throw new DomainRuleException("rule.linkage_command_not_found", "联动命令不属于所选设备的产品模型。");
            }

            ProfileSchemaValidator.EnsureValidInstance(
                targetCommand.InputSchema,
                request.Linkage.Parameters.GetRawText(),
                "rule.linkage_parameters_invalid");
            CommandEndpoints.EnsureConfirmation(context, targetCommand);
            linkage = RuleLinkage.Create(
                targetDevice.Id, request.Linkage.CommandType, request.Linkage.Parameters, request.Linkage.MaximumDepth);
        }

        var rule = await rules.CreateAsync(request.TenantId, request.Name, request.AlarmType,
            Parse<AlarmSeverity>(request.Severity, "rule.severity_invalid"), condition,
            request.CooldownSeconds, request.MaximumTriggersPerHour, linkage, cancellationToken, request.SourceRuleId);
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.RulesManage, "rule", rule.Id, "rule draft created", cancellationToken);
        return Results.Created($"/api/v1/rules/{rule.Id}", ToResponse(rule));
    }

    private static async Task<IResult> PublishRuleAsync(
        Guid id, Guid tenantId, HttpContext context, RuleService rules, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, "rule", id, cancellationToken);
        var rule = await rules.PublishAsync(tenantId, id, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.RulesManage, "rule", id, "rule published", cancellationToken);
        return Results.Ok(ToResponse(rule));
    }

    private static async Task<IResult> RollbackRuleAsync(
        Guid id, Guid tenantId, HttpContext context, RuleService rules, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.RulesManage, "rule", id, cancellationToken);
        var rule = await rules.RollbackAsync(tenantId, id, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.RulesManage, "rule", rule.Id, $"rule rolled back from {id}", cancellationToken);
        return Results.Ok(ToResponse(rule));
    }

    private static async Task<IResult> ListAlarmsAsync(
        Guid tenantId, string? status, int? limit, HttpContext context, AlarmService alarms, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.AlarmsRead, "alarm", cancellationToken: cancellationToken);
        AlarmStatus? parsed = string.IsNullOrWhiteSpace(status) ? null : Parse<AlarmStatus>(status, "alarm.status_invalid");
        return Results.Ok((await alarms.ListAsync(tenantId, parsed, limit ?? 200, cancellationToken)).Select(ToResponse));
    }

    private static async Task<IResult> AcknowledgeAlarmAsync(
        Guid id, Guid tenantId, AcknowledgeAlarmRequest request, HttpContext context, AlarmService alarms,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.AlarmsManage, "alarm", id, cancellationToken);
        var alarm = await alarms.AcknowledgeAsync(tenantId, id, actor.SubjectId, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.AlarmsManage, "alarm", id, request.Comment, cancellationToken);
        return Results.Ok(ToResponse(alarm));
    }

    private static async Task<IResult> CloseAlarmAsync(
        Guid id, Guid tenantId, HttpContext context, AlarmService alarms, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.AlarmsManage, "alarm", id, cancellationToken);
        var alarm = await alarms.CloseAsync(tenantId, id, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.AlarmsManage, "alarm", id, "alarm closed", cancellationToken);
        return Results.Ok(ToResponse(alarm));
    }

    private static T Parse<T>(string value, string code) where T : struct, Enum =>
        Enum.TryParse<T>(value, true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new DomainRuleException(code, $"Invalid {typeof(T).Name} value.");

    private static RuleResponse ToResponse(AutomationRule rule) => new(
        rule.Id, rule.RuleKey, rule.TenantId, rule.Name, rule.Version, rule.Status.ToString(), rule.AlarmType,
        rule.Severity.ToString(), new RuleConditionDto(rule.Condition.DeviceId, rule.Condition.PointId, rule.Condition.Operator.ToString(), rule.Condition.Threshold, rule.Condition.RequiredSamples,
            rule.Condition.DurationSeconds, rule.Condition.RecoveryThreshold,
            rule.Condition.AdditionalConditions?.Select(item => new RulePredicateDto(item.PointId, item.Operator.ToString(), item.Threshold)).ToArray(),
            rule.Condition.MatchMode.ToString(), rule.Condition.MaximumSampleGapSeconds),
        rule.CooldownSeconds, rule.MaximumTriggersPerHour,
        rule.Linkage is null ? null : new RuleLinkageDto(rule.Linkage.DeviceId, rule.Linkage.CommandType, rule.Linkage.Parameters, rule.Linkage.MaximumDepth),
        rule.CreatedAt, rule.PublishedAt);

    private static async Task<IReadOnlyList<AlarmResponse>> AlarmRowsAsync(IReadOnlyList<Alarm> alarms, Guid tenantId,
        bool? includeOperations, IOperationsStore store, TenantAccessService access, ActorPrincipal actor, CancellationToken ct)
    {
        var rows = alarms.Select(ToResponse).ToArray();
        if (includeOperations != true || rows.Length == 0) return rows;
        var capabilities = await access.GetCapabilitiesAsync(actor, tenantId, ct);
        var readIncidents = capabilities.Contains(new ResourceCapability(PlatformActions.OperationsRead, "alarm-incident"));
        var readOrders = capabilities.Contains(new ResourceCapability(PlatformActions.OperationsRead, "work-order"));
        if (!readIncidents && !readOrders) return rows;
        var deniedIncidents = readIncidents ? await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.OperationsRead, "alarm-incident", ct) : null;
        var deniedOrders = readOrders ? await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.OperationsRead, "work-order", ct) : null;
        var links = await store.GetAlarmLinksAsync(tenantId, rows.Select(a => a.Id).ToHashSet(), ct);
        return rows.Select(row =>
        {
            var link = links[row.Id];
            var incidentVisible = deniedIncidents is not null && (link.IncidentId is not Guid incident || !deniedIncidents.Contains(incident));
            var orderVisible = deniedOrders is not null && (link.WorkOrderId is not Guid order || !deniedOrders.Contains(order));
            return row with
            {
                IncidentVisible = incidentVisible, WorkOrderVisible = orderVisible,
                IncidentStatus = incidentVisible ? link.Status?.ToString() : null,
                CurrentStage = incidentVisible ? link.Stage : null,
                NextEscalationAt = incidentVisible ? link.NextEscalationAt : null,
                WorkOrderId = orderVisible ? link.WorkOrderId : null,
                WorkOrderNumber = orderVisible ? link.WorkOrderNumber : null
            };
        }).ToArray();
    }

    private static AlarmResponse ToResponse(Alarm alarm) => new(
        alarm.Id, alarm.TenantId, alarm.RuleId, alarm.DeviceId, alarm.AlarmType, alarm.Severity.ToString(),
        alarm.Status.ToString(), alarm.Message, alarm.CorrelationId, alarm.OccurrenceCount,
        alarm.FirstOccurredAt, alarm.LastOccurredAt, alarm.AcknowledgedAt, alarm.AcknowledgedBy,
        alarm.RecoveredAt, alarm.ClosedAt, alarm.SceneId);
}
