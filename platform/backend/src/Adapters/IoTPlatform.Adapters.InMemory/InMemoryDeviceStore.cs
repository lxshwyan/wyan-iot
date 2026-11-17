using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Devices;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryDeviceStore : IDeviceStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Device> _devices = [];

    public ValueTask AddAsync(Device device, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            var duplicate = _devices.Values.Any(existing =>
                existing.TenantId == device.TenantId
                && string.Equals(existing.ExternalId, device.ExternalId, StringComparison.OrdinalIgnoreCase));

            if (duplicate)
            {
                throw new DomainRuleException("device.external_id_duplicate", "同一租户内设备外部标识必须唯一。");
            }

            _devices.Add(device.Id, device);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<Device?> FindAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var device = _devices.GetValueOrDefault(id);
            return ValueTask.FromResult(device?.TenantId == tenantId ? device : null);
        }
    }

    public ValueTask UpdateAsync(
        Device device,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_devices.TryGetValue(device.Id, out var existing)
                || existing.TenantId != device.TenantId)
            {
                throw new ResourceNotFoundException("device.not_found", $"设备 {device.Id} 不存在。");
            }

            if (existing.Revision != expectedRevision)
            {
                throw new DomainRuleException(
                    "device.revision_conflict",
                    "设备已被其他请求修改，请刷新后重试。");
            }

            _devices[device.Id] = device;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<Device>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<Device>>(
                _devices.Values
                    .Where(device => device.TenantId == tenantId)
                    .OrderBy(device => device.Name, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<Device>> ListPageAsync(Guid tenantId, int offset, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<Device>>(_devices.Values.Where(device => device.TenantId == tenantId).OrderBy(device => device.Name, StringComparer.Ordinal).ThenBy(device => device.Id).Skip(offset).Take(limit).ToArray());
    }

    public ValueTask<IReadOnlyList<Device>> ListChildrenAsync(
        Guid tenantId,
        Guid parentDeviceId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<Device>>(
                _devices.Values
                    .Where(device =>
                        device.TenantId == tenantId && device.ParentDeviceId == parentDeviceId)
                    .OrderBy(device => device.Name, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    public ValueTask<DeviceSearchPage> SearchAsync(Guid tenantId, DeviceListFilter filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var values = _devices.Values.Where(device => device.TenantId == tenantId
                && (string.IsNullOrEmpty(filter.Search) || device.Name.Contains(filter.Search, StringComparison.OrdinalIgnoreCase) || device.ExternalId.Contains(filter.Search, StringComparison.OrdinalIgnoreCase))
                && (filter.ProductProfileId is null || device.ProductProfileId == filter.ProductProfileId)
                && (filter.Kind is null || device.Kind == filter.Kind)
                && (filter.LifecycleStatus is null || device.LifecycleStatus == filter.LifecycleStatus)
                && (filter.DeviceIds is null || filter.DeviceIds.Contains(device.Id))
                && (filter.ExcludedDeviceIds is null || !filter.ExcludedDeviceIds.Contains(device.Id)))
                .OrderBy(device => device.Name, StringComparer.Ordinal).ThenBy(device => device.Id).ToArray();
            var current = Math.Min(page, Math.Max(1, (int)Math.Ceiling(values.Length / (double)pageSize)));
            return ValueTask.FromResult(new DeviceSearchPage(values.Skip((current - 1) * pageSize).Take(pageSize).ToArray(), values.Length, current, pageSize));
        }
    }
}
