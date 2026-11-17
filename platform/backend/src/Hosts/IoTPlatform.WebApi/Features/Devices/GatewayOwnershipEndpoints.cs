using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.DriverRuntime;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed record GatewayAuthorizationRequest(string GatewayId, bool Enabled);
internal sealed record AssignGatewayRequest(string GatewayId, long ExpectedRevision, bool AuthorizeGateway = false);
internal static class GatewayOwnershipEndpoints
{
    public static IEndpointRouteBuilder MapGatewayOwnershipEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPut("/api/v1/gateway-authorizations", async (Guid tenantId, GatewayAuthorizationRequest request, HttpContext context,
            RequestSecurityService security, GatewayOwnershipService ownership, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, "runtime.manage", "gateway", cancellationToken: ct);
            await ownership.SetAuthorizationAsync(tenantId, request.GatewayId, request.Enabled, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, "runtime.manage", "gateway", null,
                request.Enabled ? "gateway tenant authorization enabled" : "gateway tenant authorization disabled", ct);
            return Results.NoContent();
        }).WithTags("Devices");
        var group = endpoints.MapGroup("/api/v1/devices/{deviceId:guid}/gateway").WithTags("Devices");
        group.MapGet("/", async (Guid tenantId, Guid deviceId, HttpContext context, RequestSecurityService security, DeviceService devices,
            GatewayOwnershipService ownership, IGatewayRuntimeStore gateways, TimeProvider clock, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", deviceId, ct);
            var device = await devices.GetRequiredAsync(tenantId, deviceId, ct);
            for (var depth = 0; device.ParentDeviceId is { } parent && depth < DeviceService.MaximumTopologyDepth; depth++)
                device = await devices.GetRequiredAsync(tenantId, parent, ct);
            var assignment = await ownership.AssignmentAsync(tenantId, device.Id, ct);
            var choices = new List<object>();
            foreach (var gateway in await gateways.ListActiveAsync(clock.GetUtcNow().AddHours(-24), ct))
            {
                var authorized = await ownership.IsAuthorizedAsync(tenantId, gateway.GatewayId, ct);
                if (authorized || actor.IsPlatformAdministrator)
                    choices.Add(new { gateway.GatewayId, authorized, online = gateway.HeartbeatAt >= clock.GetUtcNow().AddSeconds(-20), gateway.HeartbeatAt, gateway.MessagingEnabled });
            }
            return Results.Ok(new { rootDeviceId = device.Id, rootDeviceName = device.Name, assignment, gateways = choices, canAuthorize = actor.IsPlatformAdministrator });
        });
        group.MapPut("/", async (Guid tenantId, Guid deviceId, AssignGatewayRequest request, HttpContext context, RequestSecurityService security,
            DeviceService devices, ProductProfileService profiles, GatewayOwnershipService ownership, IGatewayRuntimeStore gateways, TimeProvider clock, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", deviceId, ct);
            var device = await devices.GetRequiredAsync(tenantId, deviceId, ct);
            if (device.ParentDeviceId is not null) throw new DomainRuleException("gateway.assignment_inherited", "子设备沿用根网关的采集归属，请修改根设备。");
            var gateway = (await gateways.ListActiveAsync(clock.GetUtcNow().AddHours(-24), ct)).FirstOrDefault(g => g.GatewayId == request.GatewayId)
                ?? throw new DomainRuleException("gateway.not_found", "请选择已登记的网关。");
            var profile = await profiles.GetRequiredAsync(tenantId, device.ProductProfileId, ct);
            if (device.ConnectionMode == DeviceConnectionMode.DriverManaged && !gateway.Manifests.Any(m => m.DriverId == profile.DriverId && DriverVersionRange.Matches(m.Version, profile.DriverVersionRange)))
                throw new DomainRuleException("gateway.driver_unavailable", "该网关尚未安装设备所需的驱动版本。");
            if (device.ConnectionMode == DeviceConnectionMode.PlatformAuthenticated && !gateway.MessagingEnabled)
                throw new DomainRuleException("gateway.messaging_unavailable", "该网关未启用设备消息与命令通道。");
            if (request.AuthorizeGateway)
            {
                if (!actor.IsPlatformAdministrator) throw new AccessDeniedException("gateway.platform_admin_required", "网关组织授权仅限平台管理员。");
                await ownership.SetAuthorizationAsync(tenantId, request.GatewayId, true, ct);
            }
            var result = await ownership.AssignAsync(tenantId, deviceId, request.GatewayId, request.ExpectedRevision, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device", deviceId, "collection gateway assigned", ct);
            return Results.Ok(result);
        });
        return endpoints;
    }
}
