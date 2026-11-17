using IoTPlatform.Modules.Fleet;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryDeviceLocationStore : IDeviceLocationStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid, Guid), DeviceLocation> _items = [];
    private readonly Dictionary<Guid, TenantMapSettings> _settings = [];

    public ValueTask<DeviceLocation?> FindAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.GetValueOrDefault((tenantId, deviceId)));
    }

    public ValueTask<IReadOnlyList<DeviceLocation>> ListAsync(Guid tenantId, Guid? afterDeviceId, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<DeviceLocation>>(_items.Values
            .Where(item => item.TenantId == tenantId && (afterDeviceId is null || item.DeviceId.CompareTo(afterDeviceId.Value) > 0))
            .OrderBy(item => item.DeviceId).Take(Math.Clamp(limit, 1, 501)).ToArray());
    }

    public ValueTask<bool> TrySaveAsync(DeviceLocation location, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var key = (location.TenantId, location.DeviceId);
            if ((_items.GetValueOrDefault(key)?.Revision ?? 0) != expectedRevision) return ValueTask.FromResult(false);
            _items[key] = location;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid deviceId, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_items.TryGetValue((tenantId, deviceId), out var item)
            && item.Revision == expectedRevision && _items.Remove((tenantId, deviceId)));
    }

    public ValueTask<TenantMapSettings?> GetSettingsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_settings.GetValueOrDefault(tenantId));
    }

    public ValueTask<bool> TrySaveSettingsAsync(TenantMapSettings settings, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if ((_settings.GetValueOrDefault(settings.TenantId)?.Revision ?? 0) != expectedRevision) return ValueTask.FromResult(false);
            _settings[settings.TenantId] = settings;
            return ValueTask.FromResult(true);
        }
    }
}
