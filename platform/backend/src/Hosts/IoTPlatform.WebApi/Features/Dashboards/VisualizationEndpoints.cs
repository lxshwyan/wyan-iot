using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Fleet;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Rules;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class VisualizationEndpoints
{
    public static IEndpointRouteBuilder MapVisualizationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/visualizations").WithTags("Visualizations");
        VisualizationPreferences.Map(group);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id:guid}", GetAsync);
        group.MapPost("/", CreateAsync);
        group.MapPut("/{id:guid}", UpdateAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
        group.MapGet("/{id:guid}/data", DataAsync);
        return endpoints;
    }

    private static async Task<IResult> ListAsync(Guid tenantId, HttpContext context, IVisualizationDashboardStore store,
        TenantAccessService access, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardRead, "dashboard", cancellationToken: cancellationToken);
        var rows = new List<object>();
        foreach (var dashboard in await store.ListAsync(tenantId, cancellationToken))
        {
            try { await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DashboardRead, "dashboard", dashboard.Id, cancellationToken); }
            catch (AccessDeniedException) { continue; }
            rows.Add(new { dashboard.Id, dashboard.Name, dashboard.Style, dashboard.GroupId, widgetCount = dashboard.Widgets.Count, dashboard.Revision, dashboard.UpdatedAt });
        }
        return Results.Ok(rows);
    }

    private static async Task<IResult> GetAsync(Guid tenantId, Guid id, HttpContext context, IVisualizationDashboardStore store,
        RequestSecurityService security, CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardRead, "dashboard", id, cancellationToken);
        return Results.Ok(await RequiredAsync(store, tenantId, id, cancellationToken));
    }

    private static async Task<IResult> CreateAsync(SaveVisualizationRequest request, HttpContext context, IVisualizationDashboardStore store,
        FleetService fleet, DeviceService devices, ProductProfileService products, RequestSecurityService security,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DashboardWrite, "dashboard", cancellationToken: cancellationToken);
        if (request.ExpectedRevision != 0) throw Conflict();
        await ValidateAsync(request, context, fleet, devices, products, security, cancellationToken);
        var dashboard = VisualizationDashboard.Create(Guid.NewGuid(), request.TenantId, request.Name, request.Style,
            request.GroupId, Widgets(request), time.GetUtcNow());
        if (!await store.TrySaveAsync(dashboard, 0, cancellationToken)) throw Conflict();
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DashboardWrite, "dashboard", dashboard.Id, "visualization created", cancellationToken);
        return Results.Created($"/api/v1/visualizations/{dashboard.Id}?tenantId={dashboard.TenantId}", dashboard);
    }

    private static async Task<IResult> UpdateAsync(Guid id, SaveVisualizationRequest request, HttpContext context, IVisualizationDashboardStore store,
        FleetService fleet, DeviceService devices, ProductProfileService products, RequestSecurityService security,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DashboardWrite, "dashboard", id, cancellationToken);
        var current = await RequiredAsync(store, request.TenantId, id, cancellationToken);
        await ValidateAsync(request, context, fleet, devices, products, security, cancellationToken);
        var dashboard = current.Replace(request.Name, request.Style, request.GroupId, Widgets(request), request.ExpectedRevision, time.GetUtcNow());
        if (!await store.TrySaveAsync(dashboard, request.ExpectedRevision, cancellationToken)) throw Conflict();
        await security.RecordSucceededAsync(context, actor, request.TenantId, PlatformActions.DashboardWrite, "dashboard", id, "visualization updated", cancellationToken);
        return Results.Ok(dashboard);
    }

    private static async Task<IResult> DeleteAsync(Guid tenantId, Guid id, long expectedRevision, HttpContext context,
        IVisualizationDashboardStore store, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardWrite, "dashboard", id, cancellationToken);
        await RequiredAsync(store, tenantId, id, cancellationToken);
        if (!await store.TryDeleteAsync(tenantId, id, expectedRevision, cancellationToken)) throw Conflict();
        await security.RecordSucceededAsync(context, actor, tenantId, PlatformActions.DashboardWrite, "dashboard", id, "visualization deleted", cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> DataAsync(Guid tenantId, Guid id, Guid? aliasDeviceId, HttpContext context,
        IVisualizationDashboardStore store, DeviceService devices, FleetService fleet, IAlarmStore alarms,
        TenantAccessService access, RequestSecurityService security, TimeProvider time, IPlatformDocumentStore documents, ProductProfileService products, SavedTelemetryQueryService comparisons, CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(context, tenantId, PlatformActions.DashboardRead, "dashboard", id, cancellationToken);
        var dashboard = await RequiredAsync(store, tenantId, id, cancellationToken);
        await security.AuthorizeAsync(context, tenantId, PlatformActions.DevicesRead, "device", cancellationToken: cancellationToken);
        var selected = dashboard.GroupId is Guid group ? await fleet.ResolveDeviceIdsAsync(tenantId, group, true, cancellationToken) : null;
        var deniedDevices = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.DevicesRead, "device", cancellationToken);
        var allowed = new List<Device>();
        foreach (var device in await devices.ListAsync(tenantId, cancellationToken))
        {
            if (selected is not null && !selected.Contains(device.Id)) continue;
            if (deniedDevices.Contains(device.Id)) continue;
            allowed.Add(device);
        }
        if (aliasDeviceId is { } alias)
            dashboard = dashboard with
            {
                Widgets = dashboard.Widgets.Select(widget =>
            {
                if (!widget.Configuration.TryGetProperty("deviceAlias", out var name) || name.GetString() != "primary") return widget;
                var configuration = widget.Configuration.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
                configuration["deviceId"] = JsonSerializer.SerializeToElement(alias);
                return widget with { Configuration = JsonSerializer.SerializeToElement(configuration) };
            }).ToArray()
            };
        var connections = (await devices.ListConnectionStatesAsync(tenantId, cancellationToken)).ToDictionary(item => item.DeviceId);
        var online = allowed.Count(device => connections.GetValueOrDefault(device.Id)?.Connectivity == DeviceConnectivity.Online);
        var offline = allowed.Count(device => connections.GetValueOrDefault(device.Id)?.Connectivity == DeviceConnectivity.Offline);
        AlarmQueryPage? active = null;
        var alarmAccess = true;
        if (dashboard.Widgets.Any(widget => widget.Type is "alarm-metric" or "alarm-list"))
        {
            try { await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.AlarmsRead, "alarm", cancellationToken: cancellationToken); }
            catch (AccessDeniedException) { alarmAccess = false; }
            if (alarmAccess)
            {
                var deniedAlarms = await access.GetDeniedResourceIdsAsync(actor, tenantId, PlatformActions.AlarmsRead, "alarm", cancellationToken);
                active = await alarms.QueryAsync(tenantId, allowed.Select(device => device.Id).ToHashSet(), true, 0, 20, cancellationToken, new(ExcludedIds: deniedAlarms));
            }
        }
        var allowedIds = allowed.Select(device => device.Id).ToHashSet();
        var invalidWidgetIds = dashboard.Widgets.Where(widget => widget.Type is "telemetry-value" or "telemetry-trend" or "device-control")
            .Where(widget => !widget.Configuration.TryGetProperty("deviceId", out var value) || !Guid.TryParse(value.GetString(), out var deviceId) || !allowedIds.Contains(deviceId))
            .Select(widget => widget.WidgetId).ToList();
        foreach (var widget in dashboard.Widgets.Where(w => w.Configuration.TryGetProperty("deviceAlias", out var name) && name.GetString() == "primary"))
        {
            try
            {
                var deviceId = widget.Configuration.GetProperty("deviceId").GetGuid();
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
                var device = await devices.GetRequiredAsync(tenantId, deviceId, cancellationToken);
                var model = await products.GetRequiredAsync(tenantId, device.ProductProfileId, cancellationToken);
                if (widget.Type == "device-control" ? model.Functions.Count == 0 : !model.Properties.Any(p => p.PointId == widget.Configuration.GetProperty("pointId").GetString()
                    && (widget.Type != "telemetry-trend" || p.DataType is CapabilityDataType.Integer or CapabilityDataType.Decimal)))
                    invalidWidgetIds.Add(widget.WidgetId);
            }
            catch (Exception error) when (error is DomainRuleException or AccessDeniedException or ResourceNotFoundException) { invalidWidgetIds.Add(widget.WidgetId); }
        }
        foreach (var widget in dashboard.Widgets.Where(widget => widget.Type == "telemetry-comparison"))
        {
            try
            {
                if (!widget.Configuration.TryGetProperty("queryId", out var value) || !Guid.TryParse(value.GetString(), out var queryId)) throw new DomainRuleException("visualization.query_invalid", "查询绑定无效。");
                await access.EnsureAuthorizedAsync(actor, tenantId, PlatformActions.DashboardRead, SavedTelemetryQueryService.Kind, queryId, cancellationToken);
                var query = await documents.FindAsync(tenantId, SavedTelemetryQueryService.Kind, queryId, cancellationToken) ?? throw new ResourceNotFoundException("telemetry.query_not_found", "查询不存在。");
                var series = await comparisons.ResolveAsync(tenantId, query.Read<IoTPlatform.Modules.Telemetry.SavedTelemetryQuery>(), actor, cancellationToken);
                if (series.Any(item => !allowedIds.Contains(item.Device.Id))) invalidWidgetIds.Add(widget.WidgetId);
            }
            catch (Exception error) when (error is DomainRuleException or AccessDeniedException or ResourceNotFoundException) { invalidWidgetIds.Add(widget.WidgetId); }
        }
        return Results.Ok(new
        {
            capturedAt = time.GetUtcNow(),
            total = allowed.Count,
            online,
            offline,
            unknown = allowed.Count - online - offline,
            alarmAccess,
            invalidWidgetIds,
            effectiveWidgets = dashboard.Widgets,
            activeAlarms = active?.Total,
            alarms = active?.Items.Select(alarm => new
            { alarm.Id, alarm.DeviceId, alarm.AlarmType, severity = alarm.Severity.ToString(), status = alarm.Status.ToString(), alarm.Message, alarm.LastOccurredAt }),
            devices = allowed.OrderBy(device => device.Name).ThenBy(device => device.Id).Take(20).Select(device => new
            { device.Id, device.Name, device.ExternalId, device.LifecycleStatus, connectivity = connections.GetValueOrDefault(device.Id)?.Connectivity.ToString() ?? "Unknown" })
        });
    }

    private static async ValueTask ValidateAsync(SaveVisualizationRequest request, HttpContext context, FleetService fleet,
        DeviceService devices, ProductProfileService products, RequestSecurityService security, CancellationToken cancellationToken)
    {
        var groupDevices = request.GroupId is Guid group ? await fleet.ResolveDeviceIdsAsync(request.TenantId, group, true, cancellationToken) : null;
        foreach (var widget in request.Widgets)
        {
            if (widget.Configuration.TryGetProperty("deviceAlias", out var alias)
                && (alias.ValueKind != JsonValueKind.String || alias.GetString() != "primary" || widget.Type is not ("telemetry-value" or "telemetry-trend" or "device-control")))
                throw new DomainRuleException("visualization.alias_invalid", "只有设备数值、趋势和控制组件支持主设备参数。");
            if (widget.Type == "telemetry-comparison")
            {
                if (!widget.Configuration.TryGetProperty("queryId", out var queryValue) || !Guid.TryParse(queryValue.GetString(), out var queryId))
                    throw new DomainRuleException("visualization.query_required", "请选择已保存的曲线查询。");
                var actor = await security.AuthorizeAsync(context, request.TenantId, PlatformActions.DashboardRead, SavedTelemetryQueryService.Kind, queryId, cancellationToken);
                var row = await context.RequestServices.GetRequiredService<IPlatformDocumentStore>().FindAsync(request.TenantId, SavedTelemetryQueryService.Kind, queryId, cancellationToken)
                    ?? throw new ResourceNotFoundException("telemetry.query_not_found", "所选曲线查询不存在。");
                var series = await context.RequestServices.GetRequiredService<SavedTelemetryQueryService>().ResolveAsync(request.TenantId, row.Read<IoTPlatform.Modules.Telemetry.SavedTelemetryQuery>(), actor, cancellationToken);
                if (groupDevices is not null && series.Any(item => !groupDevices.Contains(item.Device.Id)))
                    throw new DomainRuleException("visualization.group_mismatch", "查询设备必须全部属于看板分组；可编辑保存的查询范围。");
                continue;
            }
            if (widget.Type is not ("telemetry-value" or "telemetry-trend" or "device-control")) continue;
            if (widget.Configuration.ValueKind != JsonValueKind.Object || !widget.Configuration.TryGetProperty("deviceId", out var deviceValue)
                || deviceValue.ValueKind != JsonValueKind.String || !Guid.TryParse(deviceValue.GetString(), out var deviceId))
                throw new DomainRuleException("visualization.binding_invalid", "数据或控制组件需要选择真实设备。");
            if (groupDevices is not null && !groupDevices.Contains(deviceId))
                throw new DomainRuleException("visualization.group_mismatch", "组件设备必须属于看板所选分组（含下级）。");
            await security.AuthorizeAsync(context, request.TenantId, widget.Type == "device-control" ? PlatformActions.CommandsExecute : PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
            var device = await devices.GetRequiredAsync(request.TenantId, deviceId, cancellationToken);
            var profile = await products.GetRequiredAsync(request.TenantId, device.ProductProfileId, cancellationToken);
            if (widget.Type == "device-control")
            {
                if (profile.Functions.Count == 0) throw new DomainRuleException("visualization.control_unavailable", "该设备物模型没有可执行功能。");
                continue;
            }
            var pointId = widget.Configuration.TryGetProperty("pointId", out var point) && point.ValueKind == JsonValueKind.String ? point.GetString() : null;
            var definition = profile.Properties.FirstOrDefault(item => item.PointId == pointId);
            if (definition is null || widget.Type == "telemetry-trend" && definition.DataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal))
                throw new DomainRuleException("visualization.point_invalid", "请选择设备模型中的有效点位，趋势仅支持数值点位。");
            if (widget.Configuration.TryGetProperty("timePreset", out var range)
                && (range.ValueKind != JsonValueKind.String || range.GetString() is not ("1h" or "6h" or "24h" or "7d")))
                throw new DomainRuleException("visualization.range_invalid", "趋势时间范围无效。");
        }
    }

    private static DashboardWidget[] Widgets(SaveVisualizationRequest request) => request.Widgets.Select(item => new DashboardWidget(
        item.WidgetId, item.Type, item.Title, item.X, item.Y, item.Width, item.Height, item.Configuration)).ToArray();
    private static async ValueTask<VisualizationDashboard> RequiredAsync(IVisualizationDashboardStore store, Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        await store.FindAsync(tenantId, id, cancellationToken) ?? throw new ResourceNotFoundException("visualization.not_found", "看板不存在。");
    private static DomainRuleException Conflict() => new("visualization.revision_conflict", "看板已改变，请刷新后重试。");
}

internal sealed record SaveVisualizationRequest(Guid TenantId, string Name, string Style, Guid? GroupId, long ExpectedRevision, IReadOnlyList<DashboardWidgetRequest> Widgets);
