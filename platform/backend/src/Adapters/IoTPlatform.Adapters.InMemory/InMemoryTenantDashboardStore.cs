using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryTenantDashboardStore : ITenantDashboardStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, TenantDashboard> _items = [];

    public ValueTask<TenantDashboard?> FindAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.TryGetValue(tenantId, out var value) ? Clone(value) : null);
    }

    public ValueTask AddAsync(TenantDashboard dashboard, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_items.TryAdd(dashboard.TenantId, Clone(dashboard)))
                throw new InvalidOperationException("Tenant dashboard already exists.");
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> TryUpdateAsync(TenantDashboard dashboard, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_items.TryGetValue(dashboard.TenantId, out var current) || current.Revision != expectedRevision)
                return ValueTask.FromResult(false);
            _items[dashboard.TenantId] = Clone(dashboard);
            return ValueTask.FromResult(true);
        }
    }

    private static TenantDashboard Clone(TenantDashboard item) => item with
    {
        Widgets = item.Widgets.Select(widget => widget with { Configuration = widget.Configuration.Clone() }).ToArray()
    };
}
