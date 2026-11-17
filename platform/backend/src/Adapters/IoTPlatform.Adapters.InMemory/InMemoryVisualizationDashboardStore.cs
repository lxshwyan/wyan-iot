using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryVisualizationDashboardStore : IVisualizationDashboardStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid, Guid), VisualizationDashboard> _items = [];

    public ValueTask<IReadOnlyList<VisualizationDashboard>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<VisualizationDashboard>>(_items.Values
            .Where(item => item.TenantId == tenantId).OrderBy(item => item.Name).Select(Clone).ToArray());
    }

    public ValueTask<VisualizationDashboard?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.TryGetValue((tenantId, id), out var item) ? Clone(item) : null);
    }

    public ValueTask<bool> TrySaveAsync(VisualizationDashboard dashboard, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var key = (dashboard.TenantId, dashboard.Id);
            if ((_items.GetValueOrDefault(key)?.Revision ?? 0) != expectedRevision) return ValueTask.FromResult(false);
            _items[key] = Clone(dashboard);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.TryGetValue((tenantId, id), out var item)
            && item.Revision == expectedRevision && _items.Remove((tenantId, id)));
    }

    private static VisualizationDashboard Clone(VisualizationDashboard item) => item with
    { Widgets = item.Widgets.Select(widget => widget with { Configuration = widget.Configuration.Clone() }).ToArray() };
}
