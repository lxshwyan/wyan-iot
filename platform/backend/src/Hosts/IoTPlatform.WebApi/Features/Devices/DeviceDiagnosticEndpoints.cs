using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class DeviceDiagnosticEndpoints
{
    public static IEndpointRouteBuilder MapDeviceDiagnosticEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/device-diagnostics").WithTags("Device diagnostics");

        group.MapGet("/sessions", async (
            Guid tenantId,
            int? limit,
            HttpContext context,
            DeviceDiagnosticService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsRead,
                "device-diagnostic-session", cancellationToken: cancellationToken);
            var now = timeProvider.GetUtcNow();
            return Results.Ok((await service.ListAsync(tenantId, limit ?? 100, cancellationToken))
                .Select(item => ToSessionResponse(item, now)));
        }).WithName("ListDeviceDiagnosticSessions");

        group.MapPost("/sessions", async (
            StartDeviceDiagnosticRequest request,
            HttpContext context,
            DeviceService devices,
            DeviceDiagnosticService service,
            IGatewayRuntimeStore gateways,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context, request.TenantId, PlatformActions.DiagnosticsCapture,
                "device", request.DeviceId, cancellationToken);
            var device = await devices.GetRequiredAsync(request.TenantId, request.DeviceId, cancellationToken);
            if (device.LifecycleStatus != DeviceLifecycleStatus.Active)
                throw new DomainRuleException("diagnostics.device_not_active", "只有已启用设备可以开始诊断，请先完成接入和激活。");
            if (device.ConnectionMode != DeviceConnectionMode.DriverManaged || device.ParentDeviceId is not null)
                throw new DomainRuleException("diagnostics.driver_managed_required", "当前版本的协议 Trace 仅支持由 DeviceGateway 驱动托管的直连设备。");
            var activeGateways = await gateways.ListActiveAsync(
                timeProvider.GetUtcNow().AddSeconds(-15), cancellationToken);
            if (!activeGateways.SelectMany(item => item.Instances).Any(item =>
                item.DeviceId == device.Id && string.Equals(item.State, "Running", StringComparison.Ordinal)))
            {
                throw new DomainRuleException(
                    "diagnostics.gateway_unavailable",
                    "设备当前没有运行中的驱动实例，请先检查 DeviceGateway、驱动安装和设备连接状态。");
            }
            var session = await service.StartAsync(
                request.TenantId, request.DeviceId, actor.SubjectId,
                request.DurationSeconds ?? 300, request.MaxEntries ?? 200, cancellationToken);
            await security.RecordSucceededAsync(
                context, actor, request.TenantId, PlatformActions.DiagnosticsCapture,
                "device-diagnostic-session", session.Id,
                $"device diagnostic started for {request.DeviceId}; expires {session.ExpiresAt:O}; capacity {session.MaxEntries}",
                cancellationToken);
            return Results.Created(
                $"/api/v1/device-diagnostics/sessions/{session.Id}",
                ToSessionResponse(session, session.CreatedAt));
        }).WithName("StartDeviceDiagnosticSession");

        group.MapGet("/sessions/{sessionId:guid}", async (
            Guid sessionId,
            Guid tenantId,
            HttpContext context,
            DeviceDiagnosticService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var session = await service.GetRequiredAsync(tenantId, sessionId, cancellationToken);
            await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsRead,
                "device", session.DeviceId, cancellationToken);
            var traces = await service.ListTracesAsync(tenantId, sessionId, cancellationToken);
            return Results.Ok(new
            {
                session = ToSessionResponse(session, timeProvider.GetUtcNow()),
                traces,
                policy = DiagnosticPolicy(),
            });
        }).WithName("GetDeviceDiagnosticSession");

        group.MapPost("/sessions/{sessionId:guid}/stop", async (
            Guid sessionId,
            Guid tenantId,
            HttpContext context,
            DeviceDiagnosticService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var existing = await service.GetRequiredAsync(tenantId, sessionId, cancellationToken);
            var actor = await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsCapture,
                "device", existing.DeviceId, cancellationToken);
            var session = await service.StopAsync(tenantId, sessionId, cancellationToken);
            await security.RecordSucceededAsync(
                context, actor, tenantId, PlatformActions.DiagnosticsCapture,
                "device-diagnostic-session", session.Id, "device diagnostic stopped", cancellationToken);
            return Results.Ok(ToSessionResponse(session, timeProvider.GetUtcNow()));
        }).WithName("StopDeviceDiagnosticSession");

        group.MapGet("/sessions/{sessionId:guid}/export", async (
            Guid sessionId,
            Guid tenantId,
            HttpContext context,
            DeviceDiagnosticService service,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var session = await service.GetRequiredAsync(tenantId, sessionId, cancellationToken);
            var actor = await security.AuthorizeAsync(
                context, tenantId, PlatformActions.DiagnosticsCapture,
                "device", session.DeviceId, cancellationToken);
            var traces = await service.ListTracesAsync(tenantId, sessionId, cancellationToken);
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = "1.0",
                exportedAt = timeProvider.GetUtcNow(),
                session = ToSessionResponse(session, timeProvider.GetUtcNow()),
                traces,
                policy = DiagnosticPolicy(),
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
            await security.RecordSucceededAsync(
                context, actor, tenantId, PlatformActions.DiagnosticsCapture,
                "device-diagnostic-session", session.Id,
                $"device diagnostic exported; traces {traces.Count}", cancellationToken);
            return Results.File(
                payload, "application/json; charset=utf-8",
                $"device-diagnostic-{session.Id:N}.json");
        }).WithName("ExportDeviceDiagnosticSession");

        return endpoints;
    }

    private static object ToSessionResponse(DeviceDiagnosticSession session, DateTimeOffset now) => new
    {
        session.Id,
        session.TenantId,
        session.DeviceId,
        session.CreatedBy,
        status = session.EffectiveStatus(now),
        session.CreatedAt,
        session.ExpiresAt,
        session.PurgeAt,
        session.EndedAt,
        session.MaxEntries,
        session.EntryCount,
        remainingSeconds = Math.Max(0, (long)(session.ExpiresAt - now).TotalSeconds),
    };

    private static object DiagnosticPolicy() => new
    {
        minimumDurationSeconds = 30,
        maximumDurationSeconds = 900,
        maximumEntries = 500,
        activeSessionsPerTenant = DeviceDiagnosticService.TenantActiveSessionLimit,
        frameBytes = DiagnosticSanitizer.MaxFrameBytes,
        payloadCharacters = DiagnosticSanitizer.MaxPayloadCharacters,
        retentionHoursAfterCapture = 24,
        note = "仅在有效会话窗口内采集；凭据字段会脱敏，报文和载荷超限会截断并保留 SHA-256。",
    };
}

internal sealed record StartDeviceDiagnosticRequest(
    Guid TenantId,
    Guid DeviceId,
    int? DurationSeconds,
    int? MaxEntries);

internal sealed class DeviceDiagnosticRetentionWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<DeviceDiagnosticRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await PurgeAsync(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await PurgeAsync(stoppingToken);
    }

    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var count = await scope.ServiceProvider.GetRequiredService<DeviceDiagnosticService>()
                .PurgeAsync(cancellationToken);
            if (count > 0) logger.LogInformation("Purged {Count} expired device diagnostic sessions.", count);
            var commissioningCount = await scope.ServiceProvider.GetRequiredService<DeviceCommissioningService>()
                .ExpireAndPurgeAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<DataPipelineDiagnostics>().PurgeExpiredAsync(cancellationToken);
            await scope.ServiceProvider.GetRequiredService<DiscoveryCatalog>().PurgeExpiredAsync(cancellationToken);
            if (commissioningCount > 0)
                logger.LogInformation("Purged {Count} expired device commissioning runs.", commissioningCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to purge expired device diagnostic sessions.");
        }
    }
}
