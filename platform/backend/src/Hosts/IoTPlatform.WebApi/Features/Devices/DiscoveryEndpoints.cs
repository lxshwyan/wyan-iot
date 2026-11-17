using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class DiscoveryEndpoints
{
    public static IEndpointRouteBuilder MapDiscoveryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/device-discoveries").WithTags("Device discovery");
        group.MapGet("/", async (Guid tenantId, Guid? sourceDeviceId, HttpContext context, IPlatformDocumentStore documents,
            TenantAccessService access, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DiagnosticsRead, "device", sourceDeviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", sourceDeviceId, ct);
            var denied = new HashSet<Guid>(await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DiagnosticsRead, "device", ct));
            denied.UnionWith(await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", ct));
            var query = PlatformDocumentQueryParser.Read(context) with { ParentId = sourceDeviceId, DueAfter = time.GetUtcNow(), ExcludedParentIds = denied };
            var page = await documents.QueryAsync(tenantId, DiscoveryCatalog.Kind, query, ct);
            return Results.Ok(new { items = page.Items.Select(row => row.Read<DeviceDiscovery>()), page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/{id:guid}", async (Guid id, Guid tenantId, HttpContext context, DiscoveryCatalog catalog,
            RequestSecurityService security, CancellationToken ct) =>
        {
            var candidate = await catalog.RequiredAsync(tenantId, id, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DiagnosticsRead, "device", candidate.SourceDeviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", candidate.SourceDeviceId, ct);
            return Results.Ok(candidate);
        });
        return endpoints;
    }
}
