using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class LocationEndpoints
{
    public static IEndpointRouteBuilder MapLocationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/map").WithTags("Device map");
        group.MapGet("/settings", GetSettingsAsync);
        group.MapPut("/settings", SaveSettingsAsync);
        group.MapGet("/locations", ListAsync);
        group.MapGet("/places", async (Guid tenantId, string query, HttpContext context, PlaceSearchService places,
            RequestSecurityService security, CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", cancellationToken: cancellationToken);
            try { return Results.Ok(new { items = await places.SearchAsync(query, cancellationToken), attribution = "© OpenStreetMap contributors", provider = "Photon" }); }
            catch (PlaceSearchException error) { return Results.Problem(statusCode: error.Status, title: "地点搜索未完成", detail: error.Message, extensions: new Dictionary<string, object?> { ["errorCode"] = error.Code }); }
        });
        group.MapGet("/devices/{deviceId:guid}", GetAsync);
        group.MapPut("/devices/{deviceId:guid}", SaveAsync);
        group.MapDelete("/devices/{deviceId:guid}", DeleteAsync);
        return endpoints;
    }

    private static async Task<IResult> GetSettingsAsync(Guid tenantId, HttpContext context, IDeviceLocationStore store,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", cancellationToken: cancellationToken);
        var saved = await store.GetSettingsAsync(tenantId, cancellationToken);
        return Results.Ok(new { styleUrl = saved?.StyleUrl ?? TenantMapSettings.DefaultStyleUrl, revision = saved?.Revision ?? 0, coordinateSystem = "WGS84" });
    }

    private static async Task<IResult> SaveSettingsAsync(Guid tenantId, SaveMapSettingsRequest request, HttpContext context,
        IDeviceLocationStore store, RequestSecurityService security, TimeProvider time, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", cancellationToken: cancellationToken);
        var settings = TenantMapSettings.Create(tenantId, request.StyleUrl, request.ExpectedRevision + 1, time.GetUtcNow());
        if (!await store.TrySaveSettingsAsync(settings, request.ExpectedRevision, cancellationToken)) throw Conflict();
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device", null, "map provider settings updated", cancellationToken);
        return Results.Ok(settings);
    }

    private static async Task<IResult> GetAsync(Guid tenantId, Guid deviceId, HttpContext context, DeviceService devices,
        IDeviceLocationStore store, RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        return Results.Ok(new { location = await store.FindAsync(tenantId, deviceId, cancellationToken) });
    }

    private static async Task<IResult> SaveAsync(Guid tenantId, Guid deviceId, SaveLocationRequest request, HttpContext context,
        DeviceService devices, ProductProfileService products, IDeviceLocationStore store, PositionHistoryService history,
        RequestSecurityService security, TimeProvider time, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", deviceId, cancellationToken);
        var device = await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        if (device.LifecycleStatus == DeviceLifecycleStatus.Decommissioned)
            throw new DomainRuleException("location.device_retired", "退役设备不能修改位置配置。");
        var location = DeviceLocation.Create(tenantId, deviceId, request.Source, request.Longitude, request.Latitude,
            request.LongitudePointId, request.LatitudePointId, request.MaximumAgeSeconds, request.ExpectedRevision + 1, time.GetUtcNow(), request.Label);
        if (location.Source == "Telemetry")
        {
            await security.AuthorizeAsync(context, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
            var profile = await products.GetRequiredAsync(tenantId, device.ProductProfileId, cancellationToken);
            foreach (var id in new[] { location.LongitudePointId, location.LatitudePointId })
                if (!profile.Properties.Any(point => point.PointId == id && point.DataType is CapabilityDataType.Decimal or CapabilityDataType.Integer))
                    throw new DomainRuleException("location.point_invalid", "经纬度必须绑定设备物模型中的数值点位。");
        }
        if (await store.FindAsync(tenantId, deviceId, cancellationToken) is { } previous) await history.RecordFixedAsync(previous, cancellationToken);
        if (!await store.TrySaveAsync(location, request.ExpectedRevision, cancellationToken)) throw Conflict();
        await history.RecordFixedAsync(location, cancellationToken);
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device", deviceId, "device WGS84 location configured", cancellationToken);
        return Results.Ok(location);
    }

    private static async Task<IResult> DeleteAsync(Guid tenantId, Guid deviceId, long expectedRevision, HttpContext context,
        DeviceService devices, IDeviceLocationStore store, PositionHistoryService history, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesWrite, "device", deviceId, cancellationToken);
        await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
        if (await store.FindAsync(tenantId, deviceId, cancellationToken) is { } previous) await history.RecordFixedAsync(previous, cancellationToken);
        if (!await store.TryDeleteAsync(tenantId, deviceId, expectedRevision, cancellationToken)) throw Conflict();
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DevicesWrite, "device", deviceId, "device location removed", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> ListAsync(Guid tenantId, Guid? groupId, string? cursor, int? limit, HttpContext context,
        IDeviceLocationStore store, DeviceService devices, FleetService fleet, ILatestDeviceStateStore state,
        TenantAccessService access, RequestSecurityService security, TimeProvider time, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", cancellationToken: cancellationToken);
        Guid? after = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!Guid.TryParse(cursor, out var id)) throw new DomainRuleException("location.cursor_invalid", "地图分页游标无效。");
            after = id;
        }
        var pageSize = Math.Clamp(limit ?? 200, 1, 500);
        var locations = await store.ListAsync(tenantId, after, pageSize + 1, cancellationToken);
        var selected = groupId is Guid group ? await fleet.ResolveDeviceIdsAsync(tenantId, group, true, cancellationToken) : null;
        var connections = (await devices.ListConnectionStatesAsync(tenantId, cancellationToken)).ToDictionary(item => item.DeviceId);
        var rows = new List<object>();
        foreach (var location in locations.Take(pageSize))
        {
            if (selected is not null && !selected.Contains(location.DeviceId)) continue;
            try { await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DevicesRead, "device", location.DeviceId, cancellationToken); }
            catch (AccessDeniedException) { continue; }
            var device = await devices.GetRequiredAsync(tenantId, location.DeviceId, cancellationToken);
            var status = "Fixed";
            double? longitude = location.Longitude, latitude = location.Latitude;
            DateTimeOffset? observedAt = location.UpdatedAt;
            if (location.Source == "Telemetry")
            {
                status = "Missing";
                observedAt = null;
                var authorized = true;
                try { await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", location.DeviceId, cancellationToken); }
                catch (AccessDeniedException) { authorized = false; status = "Restricted"; }
                if (authorized)
                {
                    var values = await state.GetAsync(tenantId, location.DeviceId, cancellationToken);
                    var lng = values.FirstOrDefault(item => item.PointId == location.LongitudePointId);
                    var lat = values.FirstOrDefault(item => item.PointId == location.LatitudePointId);
                    if (lng is not null && lat is not null)
                    {
                        status = "Invalid";
                        if (lng.Quality == TelemetryQuality.Good && lat.Quality == TelemetryQuality.Good
                            && lng.MessageId == lat.MessageId && lng.ObservedAt == lat.ObservedAt
                            && lng.Value.ValueKind == System.Text.Json.JsonValueKind.Number && lng.Value.TryGetDouble(out var x)
                            && lat.Value.ValueKind == System.Text.Json.JsonValueKind.Number && lat.Value.TryGetDouble(out var y)
                            && DeviceLocation.ValidLongitude(x) && DeviceLocation.ValidLatitude(y) && lng.ObservedAt <= time.GetUtcNow().AddSeconds(60))
                        {
                            longitude = x; latitude = y; observedAt = lng.ObservedAt;
                            status = lng.ObservedAt < time.GetUtcNow().AddSeconds(-location.MaximumAgeSeconds) ? "Stale" : "Live";
                        }
                    }
                }
            }
            rows.Add(new
            {
                location.DeviceId,
                device.Name,
                device.ExternalId,
                device.LifecycleStatus,
                connectivity = connections.GetValueOrDefault(device.Id)?.Connectivity.ToString() ?? "Unknown",
                location.Source,
                location.Label,
                longitude,
                latitude,
                status,
                observedAt,
                location.Revision
            });
        }
        var hasMore = locations.Count > pageSize;
        return Results.Ok(new { items = rows, hasMore, nextCursor = hasMore ? locations[pageSize - 1].DeviceId.ToString() : null });
    }

    private static DomainRuleException Conflict() => new("location.revision_conflict", "位置或地图设置已改变，请刷新后重试。");
}

internal sealed record SaveLocationRequest(string Source, double? Longitude, double? Latitude,
    string? LongitudePointId, string? LatitudePointId, int MaximumAgeSeconds, long ExpectedRevision, string? Label = null);
internal sealed record SaveMapSettingsRequest(string StyleUrl, long ExpectedRevision);
