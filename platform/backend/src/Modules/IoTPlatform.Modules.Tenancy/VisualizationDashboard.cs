using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Tenancy;

public sealed record VisualizationDashboard(
    Guid Id, Guid TenantId, string Name, string Style, Guid? GroupId,
    IReadOnlyList<DashboardWidget> Widgets, long Revision, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public static readonly IReadOnlySet<string> WidgetTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "device-metric", "online-metric", "offline-metric", "alarm-metric", "device-list", "alarm-list",
        "telemetry-comparison", "device-map", "telemetry-value", "telemetry-trend", "device-control"
    };

    public static VisualizationDashboard Create(Guid id, Guid tenantId, string name, string style, Guid? groupId,
        IReadOnlyList<DashboardWidget> widgets, DateTimeOffset now)
    {
        if (style is not ("Operations" or "Monitoring" or "Field"))
            throw new DomainRuleException("visualization.style_invalid", "请选择运维总览、监控大屏或地图调度布局。");
        if (groupId == Guid.Empty || widgets.Any(widget => !WidgetTypes.Contains(widget.Type)))
            throw new DomainRuleException("visualization.configuration_invalid", "看板分组或组件类型无效。");
        var validated = TenantDashboard.Create(id, tenantId, name, widgets, now, WidgetTypes);
        var cells = new HashSet<(int X, int Y)>();
        foreach (var widget in validated.Widgets)
            for (var y = widget.Y; y < widget.Y + widget.Height; y++)
                for (var x = widget.X; x < widget.X + widget.Width; x++)
                    if (!cells.Add((x, y))) throw new DomainRuleException("visualization.layout_overlap", "看板组件不能重叠，请重新排列组件。");
        return new(id, tenantId, validated.Name, style, groupId, validated.Widgets, 1, now, now);
    }

    public VisualizationDashboard Replace(string name, string style, Guid? groupId,
        IReadOnlyList<DashboardWidget> widgets, long expectedRevision, DateTimeOffset now)
    {
        if (expectedRevision != Revision)
            throw new DomainRuleException("visualization.revision_conflict", "看板已被其他操作修改，请刷新后重试。");
        return Create(Id, TenantId, name, style, groupId, widgets, now) with { Revision = Revision + 1, CreatedAt = CreatedAt };
    }
}

public interface IVisualizationDashboardStore
{
    ValueTask<IReadOnlyList<VisualizationDashboard>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<VisualizationDashboard?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    ValueTask<bool> TrySaveAsync(VisualizationDashboard dashboard, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default);
}
