using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class DeviceCommissioningEndpoints
{
    public static IEndpointRouteBuilder MapDeviceCommissioningEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/device-commissioning").WithTags("Device commissioning");

        group.MapGet("/runs", async (
            Guid tenantId,
            int? limit,
            HttpContext context,
            DeviceCommissioningService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsRead,
                "device-commissioning-run", cancellationToken: cancellationToken);
            var now = timeProvider.GetUtcNow();
            return Results.Ok((await service.ListAsync(tenantId, limit ?? 100, cancellationToken))
                .Select(item => ToResponse(item, now)));
        }).WithName("ListDeviceCommissioningRuns");

        group.MapPost("/runs", async (
            StartDeviceCommissioningRequest request,
            HttpContext context,
            DeviceService devices,
            ProductProfileService profiles,
            DeviceCommissioningService service,
            IGatewayRuntimeStore gateways,
            TimeProvider timeProvider,
            RequestSecurityService security,
            GatewayOwnershipService ownership,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context, request.TenantId, PlatformActions.DiagnosticsCapture,
                "device", request.DeviceId, cancellationToken);
            var device = await devices.GetRequiredAsync(request.TenantId, request.DeviceId, cancellationToken);
            if (device.ParentDeviceId is not null || device.ConnectionMode != DeviceConnectionMode.DriverManaged)
                throw new DomainRuleException("commissioning.driver_managed_required", "现场调试仅支持由 DeviceGateway 驱动托管的直连设备。");
            if (device.LifecycleStatus is not DeviceLifecycleStatus.Provisioning and not DeviceLifecycleStatus.Active)
                throw new DomainRuleException("commissioning.device_state_invalid", "只有待启用或已启用设备可以运行现场调试。");

            string? assignedGateway = null;
            if (DeviceEndpoints.OwnershipEnabled(configuration))
            {
                var assignment = await ownership.AssignmentAsync(request.TenantId, device.Id, cancellationToken);
                assignedGateway = assignment?.Read<DeviceGatewayAssignment>().GatewayId;
                if (assignedGateway is null || !await ownership.IsAuthorizedAsync(request.TenantId, assignedGateway, cancellationToken))
                    throw new DomainRuleException("gateway.assignment_required", "现场调试必须使用设备已分配的采集网关。");
            }
            var profile = await profiles.GetRequiredAsync(request.TenantId, device.ProductProfileId, cancellationToken);
            if (!profile.Published)
                throw new DomainRuleException("commissioning.profile_not_published", "现场调试要求设备绑定已发布的产品 Profile。");
            var readable = profile.Properties
                .Where(point => point.AccessMode.HasFlag(PointAccessMode.Read))
                .GroupBy(point => point.PointId, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToDictionary(point => point.PointId, StringComparer.Ordinal);
            var pointIds = (request.PointIds ?? []).Select(item => item?.Trim() ?? string.Empty)
                .Where(item => item.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
            if (pointIds.Length == 0) pointIds = readable.Keys.Take(5).ToArray();
            if (pointIds.Length == 0 || pointIds.Any(pointId => !readable.ContainsKey(pointId)))
                throw new DomainRuleException("commissioning.points_invalid", "请选择 Profile 中已定义且可读取的点位。");

            var activeGateways = await gateways.ListActiveAsync(timeProvider.GetUtcNow().AddSeconds(-15), cancellationToken);
            var target = activeGateways.Where(gateway => assignedGateway is null || gateway.GatewayId == assignedGateway)
                .Where(gateway => gateway.Manifests.Any(manifest =>
                    manifest.DriverId.Equals(profile.DriverId, StringComparison.OrdinalIgnoreCase)
                    && DriverVersionRange.Matches(manifest.Version, profile.DriverVersionRange)))
                .OrderByDescending(gateway => gateway.Instances.Any(instance =>
                    instance.DeviceId == device.Id && string.Equals(instance.State, "Running", StringComparison.Ordinal)))
                .ThenBy(gateway => gateway.GatewayId, StringComparer.Ordinal)
                .FirstOrDefault()
                ?? throw new DomainRuleException(
                    "commissioning.gateway_unavailable",
                    "当前没有在线 Gateway 提供与 Profile 版本范围匹配的驱动，请先检查网关心跳和驱动安装。");

            DeviceCommissioningCommand? command = null;
            if (!string.IsNullOrWhiteSpace(request.CommandType))
            {
                if (device.LifecycleStatus != DeviceLifecycleStatus.Active)
                    throw new DomainRuleException("commissioning.command_requires_active", "测试命令只允许在已启用设备上执行。");
                await security.AuthorizeAsync(
                    context, request.TenantId, PlatformActions.CommandsExecute,
                    "device", request.DeviceId, cancellationToken);
                var definition = profile.Functions.FirstOrDefault(item => item.FunctionId == request.CommandType)
                    ?? throw new DomainRuleException("commissioning.command_not_defined", "测试命令未在设备 Profile 中定义。");
                CommandEndpoints.EnsureConfirmation(context, definition);
                var parameters = request.CommandParameters is { ValueKind: JsonValueKind.Object } value
                    ? value
                    : JsonSerializer.SerializeToElement(new { });
                ProfileSchemaValidator.EnsureValidInstance(
                    definition.InputSchema, parameters.GetRawText(), "commissioning.command_parameters_invalid");
                command = new DeviceCommissioningCommand(definition.FunctionId, parameters.GetRawText());
            }

            var run = await service.StartAsync(
                request.TenantId, request.DeviceId, actor.SubjectId, target.GatewayId,
                pointIds, command, request.TimeoutSeconds ?? 180, cancellationToken);
            await security.RecordSucceededAsync(
                context, actor, request.TenantId, PlatformActions.DiagnosticsCapture,
                "device-commissioning-run", run.Id,
                $"commissioning queued for device {request.DeviceId}; points {pointIds.Length}; command {command?.CommandType ?? "none"}",
                cancellationToken);
            return Results.Accepted(
                $"/api/v1/device-commissioning/runs/{run.Id}?tenantId={request.TenantId}",
                ToResponse(run, timeProvider.GetUtcNow()));
        }).WithName("StartDeviceCommissioningRun");

        group.MapGet("/runs/{runId:guid}", async (
            Guid runId,
            Guid tenantId,
            HttpContext context,
            DeviceCommissioningService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var run = await service.GetRequiredAsync(tenantId, runId, cancellationToken);
            await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsRead,
                "device", run.DeviceId, cancellationToken);
            return Results.Ok(new { run = ToResponse(run, timeProvider.GetUtcNow()), policy = Policy() });
        }).WithName("GetDeviceCommissioningRun");

        group.MapPost("/runs/{runId:guid}/cancel", async (
            Guid runId,
            Guid tenantId,
            HttpContext context,
            DeviceCommissioningService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var existing = await service.GetRequiredAsync(tenantId, runId, cancellationToken);
            var actor = await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsCapture,
                "device", existing.DeviceId, cancellationToken);
            var run = await service.CancelAsync(tenantId, runId, cancellationToken);
            await security.RecordSucceededAsync(
                context, actor, tenantId, PlatformActions.DiagnosticsCapture,
                "device-commissioning-run", run.Id, "commissioning cancellation requested", cancellationToken);
            return Results.Ok(ToResponse(run, timeProvider.GetUtcNow()));
        }).WithName("CancelDeviceCommissioningRun");

        return endpoints;
    }

    private static object ToResponse(DeviceCommissioningRun run, DateTimeOffset now) => new
    {
        run.Id,
        run.TenantId,
        run.DeviceId,
        run.CreatedBy,
        status = run.EffectiveStatus(now),
        run.PointIds,
        command = run.Command is null ? null : new { run.Command.CommandType, run.CommandId },
        run.CancellationRequested,
        run.CreatedAt,
        run.ExpiresAt,
        run.PurgeAt,
        run.StartedAt,
        run.EndedAt,
        stages = run.Stages.Select(stage => new
        {
            kind = stage.Kind.ToString(),
            status = stage.Status.ToString(),
            stage.StartedAt,
            stage.EndedAt,
            stage.DurationMilliseconds,
            stage.Summary,
            stage.Evidence,
            stage.ErrorCode,
            stage.ErrorMessage,
            stage.Remediation,
        }),
        run.ErrorCode,
        run.ErrorMessage,
        run.Revision,
    };

    private static object Policy() => new
    {
        minimumTimeoutSeconds = 30,
        maximumTimeoutSeconds = 600,
        maximumReadPoints = 20,
        activeRunsPerTenant = DeviceCommissioningService.TenantActiveRunLimit,
        retentionHours = 24,
        commandPolicy = "测试命令只允许已启用设备，并复用正式权限、风险确认、幂等、调度与状态回读链路。",
    };
}

internal sealed record StartDeviceCommissioningRequest(
    Guid TenantId,
    Guid DeviceId,
    IReadOnlyList<string>? PointIds,
    int? TimeoutSeconds,
    string? CommandType,
    JsonElement? CommandParameters);
