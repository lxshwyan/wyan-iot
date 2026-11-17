using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Tenancy;

public sealed record DashboardWidget(
    string WidgetId,
    string Type,
    string Title,
    int X,
    int Y,
    int Width,
    int Height,
    JsonElement Configuration);

public sealed record TenantDashboard(
    Guid Id,
    Guid TenantId,
    string Name,
    IReadOnlyList<DashboardWidget> Widgets,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static readonly IReadOnlySet<string> SupportedWidgetTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "api-health", "device-metric", "product-metric", "alarm-metric", "client-metric",
        "realtime-status", "capability-list", "realtime-feed", "latest-telemetry", "alarm-list", "device-list",
        "online-metric", "command-metric", "access-flow", "offline-metric", "failed-command-metric", "telemetry-value", "telemetry-trend",
        "device-map", "device-control"
    };

    public static TenantDashboard Create(
        Guid id,
        Guid tenantId,
        string name,
        IReadOnlyList<DashboardWidget> widgets,
        DateTimeOffset now,
        IReadOnlySet<string>? supportedWidgetTypes = null)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new DomainRuleException("dashboard.identifier_required", "仪表盘和租户标识不能为空。");
        return new TenantDashboard(id, tenantId, NormalizeName(name), NormalizeWidgets(widgets, supportedWidgetTypes), 1, now, now);
    }

    public TenantDashboard Replace(string name, IReadOnlyList<DashboardWidget> widgets, long expectedRevision, DateTimeOffset now)
    {
        if (Revision != expectedRevision)
            throw new DomainRuleException("dashboard.revision_conflict", "仪表盘已被其他用户修改，请刷新后重试。");
        return this with
        {
            Name = NormalizeName(name),
            Widgets = NormalizeWidgets(widgets),
            Revision = Revision + 1,
            UpdatedAt = now
        };
    }

    private static string NormalizeName(string value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 or > 128)
            throw new DomainRuleException("dashboard.name_invalid", "仪表盘名称长度必须在 1 到 128 个字符之间。");
        return normalized;
    }

    private static IReadOnlyList<DashboardWidget> NormalizeWidgets(IReadOnlyList<DashboardWidget> widgets, IReadOnlySet<string>? supportedWidgetTypes = null)
    {
        if (widgets.Count is < 1 or > 24)
            throw new DomainRuleException("dashboard.widgets_invalid", "仪表盘必须包含 1 到 24 个组件。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<DashboardWidget>(widgets.Count);
        foreach (var item in widgets)
        {
            var id = item.WidgetId?.Trim() ?? string.Empty;
            var type = item.Type?.Trim() ?? string.Empty;
            var title = item.Title?.Trim() ?? string.Empty;
            if (id.Length is < 1 or > 128 || !ids.Add(id))
                throw new DomainRuleException("dashboard.widget_id_invalid", "仪表盘组件标识不能为空、重复或超过 128 个字符。");
            if (!(supportedWidgetTypes ?? SupportedWidgetTypes).Contains(type))
                throw new DomainRuleException("dashboard.widget_type_invalid", $"不支持的仪表盘组件类型：{type}。");
            if (title.Length is < 1 or > 128 || item.X is < 0 or > 11 || item.Y is < 0 or > 1_000 || item.Width is < 1 or > 12 || item.Height is < 1 or > 12 || item.X + item.Width > 12)
                throw new DomainRuleException("dashboard.widget_layout_invalid", "仪表盘组件标题或 12 栏布局参数无效。");
            if (item.Configuration.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(item.Configuration.GetRawText()) > 16 * 1024)
                throw new DomainRuleException("dashboard.widget_configuration_invalid", "仪表盘组件配置必须是小于 16 KiB 的 JSON 对象。");
            result.Add(item with { WidgetId = id, Type = type, Title = title, Configuration = item.Configuration.Clone() });
        }
        return result.OrderBy(item => item.Y).ThenBy(item => item.X).ToArray();
    }
}

public interface ITenantDashboardStore
{
    ValueTask<TenantDashboard?> FindAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask AddAsync(TenantDashboard dashboard, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateAsync(TenantDashboard dashboard, long expectedRevision, CancellationToken cancellationToken = default);
}

public sealed class TenantDashboardService(
    ITenantDashboardStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public ValueTask<TenantDashboard?> FindAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        store.FindAsync(tenantId, cancellationToken);

    public async ValueTask<TenantDashboard> SaveAsync(
        Guid tenantId,
        string name,
        IReadOnlyList<DashboardWidget> widgets,
        long expectedRevision,
        Guid? requestedId = null,
        CancellationToken cancellationToken = default)
    {
        var current = await store.FindAsync(tenantId, cancellationToken);
        if (current is null)
        {
            if (expectedRevision != 0)
                throw new DomainRuleException("dashboard.revision_conflict", "仪表盘不存在，请刷新后重试。");
            var created = TenantDashboard.Create(
                requestedId ?? ids.NewGuid(),
                tenantId,
                name,
                widgets,
                timeProvider.GetUtcNow());
            await store.AddAsync(created, cancellationToken);
            return created;
        }
        var updated = current.Replace(name, widgets, expectedRevision, timeProvider.GetUtcNow());
        if (!await store.TryUpdateAsync(updated, expectedRevision, cancellationToken))
            throw new DomainRuleException("dashboard.revision_conflict", "仪表盘已被其他用户修改，请刷新后重试。");
        return updated;
    }
}
