using System.Text.Json;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Products;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.WebApi;

internal static class DashboardEndpoints
{
    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/dashboard").WithTags("Dashboard");
        group.MapGet("/", GetAsync).WithName("GetTenantDashboard");
        group.MapPut("/", SaveAsync).WithName("SaveTenantDashboard");
        return endpoints;
    }

    private static async Task<IResult> GetAsync(
        Guid tenantId,
        HttpContext context,
        TenantDashboardService service,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        await security.AuthorizeAsync(
            context, tenantId, PlatformActions.DashboardRead,
            "dashboard", cancellationToken: cancellationToken);
        var dashboard = await service.FindAsync(tenantId, cancellationToken);
        object? response = dashboard is null ? null : ToResponse(dashboard);
        return Results.Ok(new { dashboard = response });
    }

    private static async Task<IResult> SaveAsync(
        SaveDashboardRequest request,
        HttpContext context,
        TenantDashboardService service,
        DeviceService devices,
        ProductProfileService products,
        RequestSecurityService security,
        CancellationToken cancellationToken)
    {
        var actor = await security.AuthorizeAsync(
            context, request.TenantId, PlatformActions.DashboardWrite,
            "dashboard", cancellationToken: cancellationToken);
        if (request.Widgets.Any(widget => widget.Type is "device-map" or "device-control"))
            throw new DomainRuleException("dashboard.widget_requires_visualization", "地图和设备控制组件请在可视化看板中配置。");
        foreach (var widget in request.Widgets.Where(item => item.Type is "telemetry-value" or "telemetry-trend"))
        {
            if (widget.Configuration.ValueKind != JsonValueKind.Object
                || !widget.Configuration.TryGetProperty("deviceId", out var deviceValue) || deviceValue.ValueKind != JsonValueKind.String
                || !Guid.TryParse(deviceValue.GetString(), out var deviceId)
                || !widget.Configuration.TryGetProperty("pointId", out var pointValue) || pointValue.ValueKind != JsonValueKind.String)
                throw new DomainRuleException("dashboard.binding_invalid", "数据组件需要绑定当前租户的设备和点位。");
            await security.AuthorizeAsync(context, request.TenantId, PlatformActions.TelemetryRead, "device", deviceId, cancellationToken);
            var device = await devices.GetRequiredAsync(request.TenantId, deviceId, cancellationToken);
            var profile = await products.GetRequiredAsync(request.TenantId, device.ProductProfileId, cancellationToken);
            var point = profile.Properties.FirstOrDefault(item => item.PointId == pointValue.GetString());
            if (point is null || widget.Type == "telemetry-trend" && point.DataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal))
                throw new DomainRuleException("dashboard.point_invalid", "请选择设备模型中的有效点位，趋势组件只接受数值点位。");
            if (widget.Configuration.TryGetProperty("timePreset", out var range)
                && (range.ValueKind != JsonValueKind.String || range.GetString() is not ("1h" or "6h" or "24h" or "7d")))
                throw new DomainRuleException("dashboard.range_invalid", "趋势时间范围无效。");
        }
        var saved = await service.SaveAsync(
            request.TenantId,
            request.Name,
            request.Widgets.Select(item => new DashboardWidget(
                item.WidgetId, item.Type, item.Title, item.X, item.Y,
                item.Width, item.Height, item.Configuration)).ToArray(),
            request.ExpectedRevision,
            cancellationToken: cancellationToken);
        await security.RecordSucceededAsync(
            context, actor, request.TenantId, PlatformActions.DashboardWrite,
            "dashboard", saved.Id, $"dashboard revision {saved.Revision} saved", cancellationToken);
        return Results.Ok(ToResponse(saved));
    }

    private static object ToResponse(TenantDashboard dashboard) => new
    {
        dashboard.Id,
        dashboard.TenantId,
        dashboard.Name,
        dashboard.Widgets,
        dashboard.Revision,
        dashboard.CreatedAt,
        dashboard.UpdatedAt
    };
}

internal sealed record SaveDashboardRequest(
    Guid TenantId,
    string Name,
    long ExpectedRevision,
    IReadOnlyList<DashboardWidgetRequest> Widgets);

internal sealed record DashboardWidgetRequest(
    string WidgetId,
    string Type,
    string Title,
    int X,
    int Y,
    int Width,
    int Height,
    JsonElement Configuration);
