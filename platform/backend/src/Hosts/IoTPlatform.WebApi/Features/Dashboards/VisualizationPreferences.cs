using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class VisualizationPreferences
{
    private const string Kind = "visualization-default";
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/default", async (Guid tenantId, HttpContext context, IPlatformDocumentStore documents,
            IVisualizationDashboardStore dashboards, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardRead, "dashboard", cancellationToken: ct);
            var row = await documents.FindAsync(tenantId, Kind, Id(tenantId, actor.SubjectId), ct);
            var id = row?.ParentId;
            if (id is { } dashboard)
            {
                if (await dashboards.FindAsync(tenantId, dashboard, ct) is null) id = null;
                else try { await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DashboardRead, "dashboard", dashboard, ct); }
                    catch (AccessDeniedException) { id = null; }
            }
            return Results.Ok(new { dashboardId = id, revision = row?.Revision ?? 0 });
        });
        group.MapPut("/default", async (Request request, HttpContext context, IPlatformDocumentStore documents,
            IVisualizationDashboardStore dashboards, RequestSecurityService security, TimeProvider time, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DashboardRead, "dashboard", request.DashboardId, ct);
            if (request.DashboardId is { } dashboard && await dashboards.FindAsync(request.TenantId, dashboard, ct) is null)
                throw new ResourceNotFoundException("visualization.not_found", "看板不存在。");
            var id = Id(request.TenantId, actor.SubjectId);
            var row = new PlatformDocument(id, request.TenantId, Kind, "Default visualization", "Saved", null,
                DocumentData.Write(new { request.DashboardId }), request.ExpectedRevision + 1, time.GetUtcNow(), request.DashboardId);
            if (!await documents.TrySaveAsync(row, request.ExpectedRevision, ct)) throw new DomainRuleException("visualization.preference_conflict", "默认看板已变化，请刷新后重试。");
            await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DashboardRead, Kind, id, "personal default visualization updated", ct);
            return Results.Ok(new { request.DashboardId, revision = row.Revision });
        });
    }
    private static Guid Id(Guid tenant, string actor) => DocumentData.StableId($"visualization-default:{tenant}:{actor}");
    internal sealed record Request(Guid TenantId, Guid? DashboardId, long ExpectedRevision);
}
