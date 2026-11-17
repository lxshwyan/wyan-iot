using IoTPlatform.Modules.Devices;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryDeviceConnectionStateStore : IDeviceConnectionStateStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid TenantId, Guid DeviceId), DeviceConnectionState> _states = [];

    public ValueTask<DeviceConnectionState?> FindAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_states.GetValueOrDefault((tenantId, deviceId)));
        }
    }

    public ValueTask<IReadOnlyList<DeviceConnectionState>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceConnectionState>>(
                _states.Values.Where(state => state.TenantId == tenantId).ToArray());
        }
    }

    public ValueTask UpsertAsync(
        DeviceConnectionState state,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_states.TryGetValue((state.TenantId, state.DeviceId), out var existing)
                && state.Version < existing.Version)
            {
                return ValueTask.CompletedTask;
            }

            _states[(state.TenantId, state.DeviceId)] = state;
        }

        return ValueTask.CompletedTask;
    }
}
