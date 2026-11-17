using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class DataPipelineEndpoints
{
    public static IEndpointRouteBuilder MapDataPipelineEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/device-pipeline").WithTags("Device data pipeline");
        EdgeBufferEndpoints.Map(group);
        group.MapGet("/", async (Guid tenantId, Guid? deviceId, HttpContext context,
            DataPipelineDiagnostics diagnostics, DataPipelineOptions options, RequestSecurityService security,
            TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DiagnosticsRead,
                "device", deviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", deviceId, ct);
            var denied = new HashSet<Guid>(await access.GetDeniedResourceIdsAsync(actor, tenantId,
                PlatformActions.DiagnosticsRead, "device", ct));
            denied.UnionWith(await access.GetDeniedResourceIdsAsync(actor, tenantId,
                PlatformActions.TelemetryRead, "device", ct));
            denied.UnionWith(await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", ct));
            var query = PlatformDocumentQueryParser.Read(context) with { ParentId = deviceId, ExcludedParentIds = denied };
            var page = await diagnostics.QueryAsync(tenantId, query, ct);
            return Results.Ok(new
            {
                items = page.Items.Select(item =>
                {
                    var r = item.Read<DataPipelineRecord>();
                    return r with { Steps = r.Steps.Select(step => step with { Input = null, Output = null }).ToArray() };
                }),
                page.Total,
                query.Page,
                query.PageSize,
                sampled = true,
                policy = new { options.SuccessSampleSeconds, options.RetentionHours, options.MaximumRecordsPerDevice },
            });
        });
        group.MapGet("/{id:guid}", async (Guid id, Guid tenantId, HttpContext context,
            DataPipelineDiagnostics diagnostics, RequestSecurityService security, CancellationToken ct) =>
        {
            var record = await diagnostics.FindAsync(tenantId, id, ct)
                ?? throw new ResourceNotFoundException("pipeline.trace_not_found", "该链路记录不存在或已超过保留时间。");
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DiagnosticsRead, "device", record.DeviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", record.DeviceId, ct);
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", record.DeviceId, ct);
            return Results.Ok(record);
        });
        return endpoints;
    }
}
