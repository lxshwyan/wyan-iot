using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class SavedTelemetryQueryService(IPlatformDocumentStore documents, DeviceService devices,
    ProductProfileService products, FleetService fleet, TenantAccessService access, ITelemetryTimeSeriesStore telemetry, TimeProvider time)
{
    internal const string Kind = "telemetry-query";
    internal async ValueTask<IReadOnlyList<(Device Device, PointDefinition Point, string Label)>> ResolveAsync(Guid tenantId, SavedTelemetryQuery definition, ActorPrincipal actor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(definition.Name) || definition.Name.Length > 128 || definition.Series is null || definition.Series.Count is < 1 or > 8
            || definition.RangeHours is < 1 or > 720 || definition.BucketSeconds is < 1 or > 86400)
            throw new DomainRuleException("telemetry.query_invalid", "请填写名称并选择1到8条曲线，时间范围最多30天。");
        var result = new List<(Device, PointDefinition, string)>(); var seen = new HashSet<(Guid, string)>();
        foreach (var series in definition.Series)
        {
            if (series is null || string.IsNullOrWhiteSpace(series.PointId) || series.Label?.Length > 128 || (series.DeviceId is null) == (series.GroupId is null))
                throw new DomainRuleException("telemetry.series_invalid", "每条曲线需要选择设备或动态分组及数值点位。");
            IReadOnlySet<Guid> ids;
            if (series.GroupId is { } groupId)
            {
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device-group", groupId, ct);
                ids = await fleet.ResolveDeviceIdsAsync(tenantId, groupId, true, ct);
                if (ids.Count > 20) throw new DomainRuleException("telemetry.group_too_large", "单条动态曲线最多展开20台设备，请选择更小分组。");
            }
            else ids = new HashSet<Guid> { series.DeviceId!.Value };
            foreach (var id in ids.Order())
            {
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", id, ct);
                var device = await devices.GetRequiredAsync(tenantId, id, ct); var profile = await products.GetRequiredAsync(tenantId, device.ProductProfileId, ct);
                var point = profile.Properties.FirstOrDefault(point => point.PointId == series.PointId && point.DataType is CapabilityDataType.Decimal or CapabilityDataType.Integer);
                if (point is null) { if (series.GroupId is not null) continue; throw new DomainRuleException("telemetry.point_invalid", "请选择当前产品物模型中的数值属性。"); }
                if (seen.Add((id, point.PointId))) result.Add((device, point, string.IsNullOrWhiteSpace(series.Label) ? $"{device.Name} · {point.Name}" : series.GroupId is null ? series.Label : $"{series.Label} · {device.Name}"));
                if (result.Count > 20) throw new DomainRuleException("telemetry.series_too_many", "最多同时对比20条实际曲线，请缩小分组。");
            }
        }
        return result;
    }

    internal async ValueTask<PlatformDocument> SaveAsync(Guid tenantId, Guid id, long expectedRevision, SavedTelemetryQuery definition, ActorPrincipal actor, CancellationToken ct)
    {
        await ResolveAsync(tenantId, definition, actor, ct);
        var now = time.GetUtcNow(); var row = new PlatformDocument(id, tenantId, Kind, definition.Name.Trim(), "Saved", null, DocumentData.Write(definition), expectedRevision + 1, now);
        if (!await documents.TrySaveAsync(row, expectedRevision, ct)) throw new DomainRuleException("telemetry.query_conflict", "查询已变化，请刷新后重试。");
        return row;
    }

    internal async ValueTask<object> RunAsync(Guid tenantId, SavedTelemetryQuery definition, ActorPrincipal actor, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var series = await ResolveAsync(tenantId, definition, actor, ct); var end = to ?? time.GetUtcNow(); var start = from ?? end.AddHours(-definition.RangeHours);
        if (end <= start || end - start > TimeSpan.FromDays(30) || end > time.GetUtcNow().AddMinutes(1)) throw new DomainRuleException("telemetry.range_invalid", "时间范围需在过去30天以内，结束时间应晚于开始时间。");
        var bucket = Math.Max(definition.BucketSeconds, (int)Math.Ceiling((end - start).TotalSeconds / 600));
        var rows = new List<object>();
        foreach (var (device, point, label) in series)
        {
            var aggregates = await telemetry.AggregateAsync(new(tenantId, device.Id, point.PointId, start, end, 1000), TimeSpan.FromSeconds(bucket), ct);
            rows.Add(new { deviceId = device.Id, point.PointId, label, point.Unit, samples = aggregates.Select(sample => new { time = sample.BucketStart, value = sample.Average, sample.Minimum, sample.Maximum, sample.Count, quality = sample.Quality.ToString() }) });
        }
        return new { from = start, to = end, bucketSeconds = bucket, capturedAt = time.GetUtcNow(), series = rows };
    }
}

internal static class SavedTelemetryQueryEndpoints
{
    public static IEndpointRouteBuilder MapSavedTelemetryQueryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/telemetry-queries").WithTags("Saved telemetry comparisons");
        group.MapGet("/", async (Guid tenantId, HttpContext context, IPlatformDocumentStore store, RequestSecurityService security, TenantAccessService access, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardRead, SavedTelemetryQueryService.Kind, cancellationToken: ct);
            var query = PlatformDocumentQueryParser.Read(context) with { ExcludedIds = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DashboardRead, SavedTelemetryQueryService.Kind, ct) };
            var page = await store.QueryAsync(tenantId, SavedTelemetryQueryService.Kind, query, ct); return Results.Ok(new { page.Items, page.Total, query.Page, query.PageSize });
        });
        group.MapPost("/", async (SaveTelemetryQueryRequest request, HttpContext context, SavedTelemetryQueryService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var id = Guid.NewGuid(); var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DashboardWrite, SavedTelemetryQueryService.Kind, id, ct);
            return Results.Ok(await service.SaveAsync(request.TenantId, id, request.ExpectedRevision, request.Definition, actor, ct));
        });
        group.MapPut("/{id:guid}", async (Guid id, SaveTelemetryQueryRequest request, HttpContext context, SavedTelemetryQueryService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DashboardWrite, SavedTelemetryQueryService.Kind, id, ct);
            return Results.Ok(await service.SaveAsync(request.TenantId, id, request.ExpectedRevision, request.Definition, actor, ct));
        });
        group.MapPost("/preview", async (RunTelemetryQueryRequest request, HttpContext context, SavedTelemetryQueryService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.TelemetryRead, "device", cancellationToken: ct);
            return Results.Ok(await service.RunAsync(request.TenantId, request.Definition, actor, request.From, request.To, ct));
        });
        group.MapGet("/{id:guid}/data", async (Guid id, Guid tenantId, DateTimeOffset? from, DateTimeOffset? to, HttpContext context, IPlatformDocumentStore store, SavedTelemetryQueryService service, RequestSecurityService security, CancellationToken ct) =>
        {
            var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardRead, SavedTelemetryQueryService.Kind, id, ct);
            var row = await store.FindAsync(tenantId, SavedTelemetryQueryService.Kind, id, ct) ?? throw new ResourceNotFoundException("telemetry.query_not_found", "保存的查询不存在。");
            return Results.Ok(await service.RunAsync(tenantId, row.Read<SavedTelemetryQuery>(), actor, from, to, ct));
        });
        group.MapDelete("/{id:guid}", async (Guid id, Guid tenantId, long expectedRevision, HttpContext context, IPlatformDocumentStore store, IVisualizationDashboardStore dashboards, RequestSecurityService security, CancellationToken ct) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardWrite, SavedTelemetryQueryService.Kind, id, ct);
            if ((await dashboards.ListAsync(tenantId, ct)).Any(board => board.Widgets.Any(widget => widget.Type == "telemetry-comparison" && widget.Configuration.TryGetProperty("queryId", out var value) && value.GetString() == id.ToString())))
                throw new DomainRuleException("telemetry.query_in_use", "可视化看板正在引用该查询，请先移除对应组件。");
            if (!await store.TryDeleteAsync(tenantId, SavedTelemetryQueryService.Kind, id, expectedRevision, ct)) throw new DomainRuleException("telemetry.query_conflict", "查询不存在或已变化，请刷新。");
            return Results.NoContent();
        });
        return endpoints;
    }
}

internal sealed record SaveTelemetryQueryRequest(Guid TenantId, SavedTelemetryQuery Definition, long ExpectedRevision = 0);
internal sealed record RunTelemetryQueryRequest(Guid TenantId, SavedTelemetryQuery Definition, DateTimeOffset? From = null, DateTimeOffset? To = null);
