using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Fleet;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryFleetStore : IFleetStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DeviceGroup> _groups = [];
    private readonly Dictionary<(Guid TenantId, Guid DeviceId, string Key), DeviceTag> _tags = [];

    public ValueTask AddGroupAsync(DeviceGroup group, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            EnsureNameAvailable(group, null);
            _groups.Add(group.Id, group);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<DeviceGroup?> FindGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var group = _groups.GetValueOrDefault(groupId);
            return ValueTask.FromResult(group?.TenantId == tenantId ? group : null);
        }
    }

    public ValueTask<IReadOnlyList<DeviceGroup>> ListGroupsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceGroup>>(_groups.Values
                .Where(group => group.TenantId == tenantId)
                .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray());
        }
    }

    public ValueTask UpdateGroupAsync(DeviceGroup group, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_groups.TryGetValue(group.Id, out var current) || current.TenantId != group.TenantId)
                throw new DomainRuleException("fleet.group_not_found", "设备分组不存在。");
            if (current.Revision != expectedRevision)
                throw new DomainRuleException("fleet.group_revision_conflict", "设备分组已被其他操作修改，请刷新后重试。");
            EnsureNameAvailable(group, group.Id);
            _groups[group.Id] = group;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> DeleteGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_groups.TryGetValue(groupId, out var group) && group.TenantId == tenantId && _groups.Remove(groupId));
        }
    }

    public ValueTask<IReadOnlyList<DeviceTag>> ListTagsAsync(Guid tenantId, Guid? deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceTag>>(_tags.Values
                .Where(tag => tag.TenantId == tenantId && (deviceId is null || tag.DeviceId == deviceId))
                .OrderBy(tag => tag.DeviceId)
                .ThenBy(tag => tag.Key, StringComparer.Ordinal)
                .ToArray());
        }
    }

    public ValueTask UpsertTagAsync(DeviceTag tag, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _tags[(tag.TenantId, tag.DeviceId, tag.Key)] = tag;
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> RemoveTagAsync(Guid tenantId, Guid deviceId, string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_tags.Remove((tenantId, deviceId, key)));
    }

    private void EnsureNameAvailable(DeviceGroup group, Guid? excludingId)
    {
        if (_groups.Values.Any(existing => existing.TenantId == group.TenantId
            && existing.Id != excludingId
            && string.Equals(existing.Name, group.Name, StringComparison.OrdinalIgnoreCase)))
            throw new DomainRuleException("fleet.group_name_duplicate", "设备分组名称已存在。");
    }
}
