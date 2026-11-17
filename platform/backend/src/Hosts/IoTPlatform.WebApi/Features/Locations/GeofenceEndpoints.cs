using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class GeofenceEndpoints
{
    public static IEndpointRouteBuilder MapGeofenceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/map").WithTags("Position history and geofences");
        group.MapGet("/devices/{deviceId:guid}/history", async (Guid tenantId, Guid deviceId, DateTimeOffset from, DateTimeOffset to,
            HttpContext context, IPlatformDocumentStore store, IDeviceLocationStore locations, PositionHistoryService history, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", deviceId, ct);
            if (await locations.FindAsync(tenantId, deviceId, ct) is { } current) await history.RecordFixedAsync(current, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, ct);
            if (to <= from || to - from > TimeSpan.FromDays(30)) throw new DomainRuleException("position.range_invalid", "轨迹查询每次最多30天。");
            var query = PlatformDocumentQueryParser.Read(context) with { ParentId = deviceId, DueBefore = to, DueAfter = from };
            var page = await store.QueryAsync(tenantId, PositionHistoryService.Kind, query, ct);
            return Results.Ok(new { items = page.Items.Select(row => row.Read<PositionFix>()), page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/geofences", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "geofence", cancellationToken: ct);
            var query = PlatformDocumentQueryParser.Read(context) with { ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "geofence", ct) };
            var page = await store.QueryAsync(tenantId, PositionHistoryService.Fences, query, ct); return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapPost("/geofences", async (SaveGeofenceRequest request, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
            await SaveAsync(Guid.NewGuid(), request, context, store, security, time, ct));
        group.MapPut("/geofences/{id:guid}", SaveAsync);
        group.MapDelete("/geofences/{id:guid}", async (Guid id, Guid tenantId, long expectedRevision, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "geofence", id, ct);
            for (var pageNumber = 1; ; pageNumber++)
            {
                var scenes = await store.QueryAsync(tenantId, SceneService.Scenes, new(pageNumber, 100), ct);
                if (scenes.Items.Any(scene => scene.Read<SceneState>().Definition.Conditions.Any(condition => condition.GeofenceId == id)))
                    throw new DomainRuleException("geofence.in_use", "场景正在引用该围栏，请先修改场景条件。");
                if (pageNumber * 100 >= scenes.Total) break;
            }
            if (!await store.TryDeleteAsync(tenantId, PositionHistoryService.Fences, id, expectedRevision, ct)) throw new DomainRuleException("geofence.conflict", "围栏已变化，请刷新后重试。");
            return Results.NoContent();
        });
        return endpoints;
    }

    private static async Task<IResult> SaveAsync(Guid id, SaveGeofenceRequest request, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TimeProvider time, CancellationToken ct)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "geofence", id, ct);
        var definition = request.Definition.Validate(); var row = new PlatformDocument(id, request.TenantId, PositionHistoryService.Fences, definition.Name,
            definition.Enabled ? "Enabled" : "Disabled", null, DocumentData.Write(definition), request.ExpectedRevision + 1, time.GetUtcNow());
        if (!await store.TrySaveAsync(row, request.ExpectedRevision, ct)) throw new DomainRuleException("geofence.conflict", "围栏已变化，请刷新后重试。");
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DevicesWrite, "geofence", id, "geofence configuration saved", ct);
        return Results.Ok(row);
    }
}
internal sealed record SaveGeofenceRequest(Guid TenantId, Geofence Definition, long ExpectedRevision = 0);
