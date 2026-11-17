using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class EdgeBufferEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/edge", async (Guid tenantId, Guid? deviceId, HttpContext context,
            IGatewayRuntimeStore gateways, IDeviceStore deviceStore, RequestSecurityService security, TenantAccessService access,
            TimeProvider time, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DiagnosticsRead, "device", deviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", deviceId, ct);
            var denied = new HashSet<Guid>(await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DiagnosticsRead, "device", ct));
            denied.UnionWith(await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", ct));
            var devices = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", ct);
            denied.UnionWith(devices);
            var known = (await deviceStore.ListAsync(tenantId, ct)).Select(d => d.Id).ToHashSet();
            var now = time.GetUtcNow();
            var reports = await gateways.ListActiveAsync(now.AddHours(-24), ct);
            return Results.Ok(reports.Where(r => r.Edge is not null).Select(r => new
            {
                r.GatewayId,
                r.HeartbeatAt,
                online = r.HeartbeatAt >= now.AddSeconds(-15),
                r.Edge!.ConfigurationConfirmedAt,
                r.Edge.UsingCachedConfiguration,
                r.Edge.MaximumPayloadBytes,
                r.Edge.MaximumMessages,
                r.Edge.RetentionHours,
                devices = r.Edge.Devices.Where(d => d.TenantId == tenantId && !denied.Contains(d.DeviceId)
                    && (deviceId is null || d.DeviceId == deviceId)).ToArray(),
                visible = r.Instances.Any(i => known.Contains(i.DeviceId) && !denied.Contains(i.DeviceId) && (deviceId is null || i.DeviceId == deviceId))
                    || r.Edge.Devices.Any(d => d.TenantId == tenantId && !denied.Contains(d.DeviceId) && (deviceId is null || d.DeviceId == deviceId)),
            }).Where(r => r.visible));
        });
        group.MapPost("/edge/actions", async (Request request, HttpContext context, IGatewayRuntimeStore gateways,
            DeviceService devices, IPlatformDocumentStore documents, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DiagnosticsCapture, "device", request.DeviceId, ct);
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "device", request.DeviceId, ct);
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.TelemetryRead, "device", request.DeviceId, ct);
            await devices.GetRequiredAsync(request.TenantId, request.DeviceId, ct);
            if (request.RequestId == Guid.Empty || request.Action is not ("RetryQuarantined" or "DiscardExpired"))
                throw new DomainRuleException("edge.action_invalid", "请选择有效的缓存操作。");
            if (request.Action == "DiscardExpired" && !request.ConfirmExpired)
                throw new DomainRuleException("edge.confirmation_required", "清理已过期数据需要明确确认。");
            var id = DocumentData.StableId($"edge-action:{request.TenantId}:{request.RequestId}");
            var existing = await documents.FindAsync(request.TenantId, "edge-buffer-action", id, ct);
            if (existing is not null)
            {
                var previous = existing.Read<EdgeBufferAction>();
                if (previous.DeviceId != request.DeviceId || previous.Action != request.Action || previous.GatewayId != request.GatewayId)
                    throw new DomainRuleException("edge.request_mismatch", "请求标识已用于其他操作。");
                return Results.Ok(existing);
            }
            var report = (await gateways.ListActiveAsync(time.GetUtcNow().AddSeconds(-15), ct))
                .FirstOrDefault(r => r.GatewayId == request.GatewayId && r.Edge is not null)
                ?? throw new DomainRuleException("edge.gateway_unavailable", "网关当前不可达，请恢复连接后重试。");
            if (!report.Edge!.Devices.Any(d => d.TenantId == request.TenantId && d.DeviceId == request.DeviceId))
                throw new DomainRuleException("edge.buffer_not_found", "该网关没有此设备的缓存记录。");
            var data = new EdgeBufferAction(request.GatewayId, request.DeviceId, request.Action, actor.SubjectId, time.GetUtcNow().AddMinutes(2));
            var row = new PlatformDocument(id, request.TenantId, "edge-buffer-action", request.Action, "Pending", time.GetUtcNow(),
                DocumentData.Write(data), 1, time.GetUtcNow(), DocumentData.StableId("gateway:" + request.GatewayId));
            if (!await documents.TrySaveAsync(row, 0, ct)) throw new DomainRuleException("edge.action_conflict", "操作已提交，请刷新。");
            await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DiagnosticsCapture,
                "edge-buffer-action", id, $"{request.Action} queued for device {request.DeviceId}", ct);
            return Results.Accepted($"/api/v1/device-pipeline/edge/actions/{id}?tenantId={request.TenantId}", row);
        });
        group.MapGet("/edge/actions/{id:guid}", async (Guid id, Guid tenantId, HttpContext context,
            IPlatformDocumentStore documents, RequestSecurityService security, CancellationToken ct) =>
        {
            var row = await documents.FindAsync(tenantId, "edge-buffer-action", id, ct)
                ?? throw new ResourceNotFoundException("edge.action_not_found", "缓存操作不存在。");
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DiagnosticsRead, "device", row.Read<EdgeBufferAction>().DeviceId, ct);
            return Results.Ok(row);
        });
    }

    internal sealed record Request(Guid TenantId, Guid DeviceId, string GatewayId, string Action, Guid RequestId, bool ConfirmExpired = false);
}
