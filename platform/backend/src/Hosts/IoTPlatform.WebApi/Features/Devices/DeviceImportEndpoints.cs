using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class DeviceImportEndpoints
{
    public static IEndpointRouteBuilder MapDeviceImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/fleet/imports").WithTags("Device import batches");
        group.MapPost("/preview", async (PreviewDeviceImportRequest request, HttpContext context, DeviceImportService service,
            RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DevicesWrite, "fleet-import", cancellationToken: ct);
            var row = await service.PreviewAsync(request.TenantId, request.RequestId, request.FileName, request.ProductProfileId,
                request.PrepareAccess, request.Rows, actor, ct);
            await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DevicesWrite, "fleet-import", row.Id, "device file preflight completed", ct);
            return Results.Ok(DeviceImportService.PublicBatch(row));
        });
        group.MapGet("/", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store,
            RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "fleet-import", cancellationToken: ct);
            var query = PlatformDocumentQueryParser.Read(context) with
            {
                DataProjection = "Summary",
                ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesWrite, "fleet-import", ct)
            };
            var page = await store.QueryAsync(tenantId, DeviceImportService.Kind, query, ct);
            return Results.Ok(new { items = page.Items.Select(row => new { row.Id, row.Name, row.State, row.Revision, row.UpdatedAt, summary = row.Data }), page.Total, query.Page, query.PageSize });
        });
        group.MapGet("/{id:guid}", async (Guid tenantId, Guid id, bool? includeReporting, HttpContext context, IPlatformDocumentStore store,
            RequestSecurityService security, TenantAccessService access, ILatestDeviceStateStore latest, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, ct);
            var batch = await RequiredAsync(store, tenantId, id, ct);
            if (includeReporting != true) return Results.Ok(DeviceImportService.PublicBatch(batch));
            var denied = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", ct);
            var visible = batch.Read<DeviceImportBatch>().Rows
                .Where(item => item.Status is "Created" or "Active" or "NeedsAttention")
                .Select(item => item.DeviceId).Where(device => !denied.Contains(device)).ToHashSet();
            var reported = visible.Count > 0 ? await latest.GetReportedDevicesAsync(tenantId, visible, ct) : new HashSet<Guid>();
            return Results.Ok(DeviceImportService.PublicBatch(batch, visible, reported));
        });
        group.MapPost("/{id:guid}/confirm", async (Guid tenantId, Guid id, long expectedRevision, HttpContext context,
            IPlatformDocumentStore store, DeviceImportService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, ct);
            var row = await service.QueueAsync(await RequiredAsync(store, tenantId, id, ct), expectedRevision, actor, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, "device import confirmed", ct);
            return Results.Accepted($"/api/v1/fleet/imports/{id}?tenantId={tenantId}", DeviceImportService.PublicBatch(row));
        });
        group.MapPost("/{id:guid}/credentials", async (Guid tenantId, Guid id, HttpContext context, IPlatformDocumentStore store,
            DeviceImportService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, ct);
            context.Response.Headers.CacheControl = "no-store";
            var credentials = await service.ExportCredentialsAsync(await RequiredAsync(store, tenantId, id, ct), actor, ct);
            await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, "import credentials exported once", ct);
            return Results.Ok(new { credentials });
        });
        group.MapPut("/{id:guid}/rows/{rowNumber:int}", async (Guid tenantId, Guid id, int rowNumber, CorrectDeviceImportRequest request,
            HttpContext context, IPlatformDocumentStore store, DeviceImportService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, ct);
            return Results.Ok(DeviceImportService.PublicBatch(await service.CorrectAsync(await RequiredAsync(store, tenantId, id, ct), request.ExpectedRevision, rowNumber, request.Input, actor, ct)));
        });
        group.MapDelete("/{id:guid}", async (Guid tenantId, Guid id, long expectedRevision, HttpContext context,
            IPlatformDocumentStore store, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "fleet-import", id, ct);
            var row = await RequiredAsync(store, tenantId, id, ct);
            if (row.State is not ("Prepared" or "Invalid")) throw new DomainRuleException("import.already_confirmed", "已确认的批次需保留设备建档记录。");
            if (!await store.TryDeleteAsync(tenantId, DeviceImportService.Kind, id, expectedRevision, ct)) throw DeviceImportService.Conflict();
            return Results.NoContent();
        });
        return endpoints;
    }

    private static async ValueTask<PlatformDocument> RequiredAsync(IPlatformDocumentStore store, Guid tenantId, Guid id, CancellationToken ct) =>
        await store.FindAsync(tenantId, DeviceImportService.Kind, id, ct) ?? throw new ResourceNotFoundException("import.not_found", "导入批次不存在。");
}

internal sealed record PreviewDeviceImportRequest(Guid TenantId, Guid RequestId, string FileName, Guid ProductProfileId, bool PrepareAccess, IReadOnlyList<DeviceImportInput> Rows);
internal sealed record CorrectDeviceImportRequest(long ExpectedRevision, DeviceImportInput Input);
