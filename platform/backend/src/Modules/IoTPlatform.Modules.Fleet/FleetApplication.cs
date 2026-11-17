using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Fleet;

public interface IFleetStore
{
    ValueTask AddGroupAsync(DeviceGroup group, CancellationToken cancellationToken = default);
    ValueTask<DeviceGroup?> FindGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceGroup>> ListGroupsAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask UpdateGroupAsync(DeviceGroup group, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> DeleteGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceTag>> ListTagsAsync(Guid tenantId, Guid? deviceId, CancellationToken cancellationToken = default);
    ValueTask UpsertTagAsync(DeviceTag tag, CancellationToken cancellationToken = default);
    ValueTask<bool> RemoveTagAsync(Guid tenantId, Guid deviceId, string key, CancellationToken cancellationToken = default);
}

public sealed class FleetService(
    IFleetStore store,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    private const int MaxGroupDepth = 8;

    public async ValueTask<DeviceGroup> CreateGroupAsync(
        Guid tenantId,
        Guid? parentGroupId,
        string name,
        string? description,
        Guid? requestedId = null,
        CancellationToken cancellationToken = default)
    {
        var id = requestedId ?? idGenerator.NewGuid();
        var groups = await store.ListGroupsAsync(tenantId, cancellationToken);
        EnsureValidParent(groups, id, parentGroupId);
        var group = DeviceGroup.Create(id, tenantId, parentGroupId, name, description, timeProvider.GetUtcNow());
        await store.AddGroupAsync(group, cancellationToken);
        return group;
    }

    public ValueTask<IReadOnlyList<DeviceGroup>> ListGroupsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListGroupsAsync(tenantId, cancellationToken);

    public async ValueTask<DeviceGroup> GetRequiredGroupAsync(
        Guid tenantId,
        Guid groupId,
        CancellationToken cancellationToken = default) =>
        await store.FindGroupAsync(tenantId, groupId, cancellationToken)
        ?? throw new ResourceNotFoundException("fleet.group_not_found", "设备分组不存在。");

    public async ValueTask<DeviceGroup> UpdateGroupAsync(
        Guid tenantId,
        Guid groupId,
        long expectedRevision,
        Guid? parentGroupId,
        string name,
        string? description,
        CancellationToken cancellationToken = default) =>
        await UpdateConfigurationAsync(tenantId, groupId, expectedRevision, parentGroupId, name, description, null, null, cancellationToken);

    public async ValueTask<DeviceGroup> UpdateConfigurationAsync(
        Guid tenantId,
        Guid groupId,
        long expectedRevision,
        Guid? parentGroupId,
        string name,
        string? description,
        IReadOnlyCollection<Guid>? deviceIds,
        IReadOnlySet<Guid>? availableDeviceIds,
        CancellationToken cancellationToken = default)
    {
        var current = await GetRequiredGroupAsync(tenantId, groupId, cancellationToken);
        EnsureRevision(current, expectedRevision);
        var groups = await store.ListGroupsAsync(tenantId, cancellationToken);
        EnsureValidParent(groups, groupId, parentGroupId);
        if (deviceIds is not null && (availableDeviceIds is null || deviceIds.Any(id => !availableDeviceIds.Contains(id))))
            throw new DomainRuleException("fleet.group_device_not_found", "分组包含不存在或不属于当前租户的设备。");
        var updated = current.ReplaceDetails(parentGroupId, name, description, timeProvider.GetUtcNow());
        if (deviceIds is not null)
            updated = updated with { DeviceIds = current.ReplaceMembers(deviceIds, timeProvider.GetUtcNow()).DeviceIds };
        await store.UpdateGroupAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<DeviceGroup> ReplaceMembersAsync(
        Guid tenantId,
        Guid groupId,
        long expectedRevision,
        IReadOnlyCollection<Guid> deviceIds,
        IReadOnlySet<Guid> availableDeviceIds,
        CancellationToken cancellationToken = default)
    {
        var current = await GetRequiredGroupAsync(tenantId, groupId, cancellationToken);
        EnsureRevision(current, expectedRevision);
        if (deviceIds.Any(deviceId => !availableDeviceIds.Contains(deviceId)))
        {
            throw new DomainRuleException("fleet.group_device_not_found", "分组包含不存在或不属于当前租户的设备。");
        }

        var updated = current.ReplaceMembers(deviceIds, timeProvider.GetUtcNow());
        await store.UpdateGroupAsync(updated, expectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask<bool> DeleteGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var groups = await store.ListGroupsAsync(tenantId, cancellationToken);
        if (groups.Any(group => group.ParentGroupId == groupId))
        {
            throw new DomainRuleException("fleet.group_has_children", "请先移动或删除下级分组。");
        }

        return await store.DeleteGroupAsync(tenantId, groupId, cancellationToken);
    }

    public async ValueTask<IReadOnlySet<Guid>> ResolveDeviceIdsAsync(
        Guid tenantId,
        Guid groupId,
        bool includeDescendants,
        CancellationToken cancellationToken = default)
    {
        var groups = await store.ListGroupsAsync(tenantId, cancellationToken);
        if (groups.All(group => group.Id != groupId))
        {
            throw new ResourceNotFoundException("fleet.group_not_found", "设备分组不存在。");
        }

        var selectedIds = new HashSet<Guid> { groupId };
        if (includeDescendants)
        {
            var pending = new Queue<Guid>();
            pending.Enqueue(groupId);
            while (pending.TryDequeue(out var parentId))
            {
                foreach (var child in groups.Where(group => group.ParentGroupId == parentId))
                {
                    if (selectedIds.Add(child.Id)) pending.Enqueue(child.Id);
                }
            }
        }

        return groups.Where(group => selectedIds.Contains(group.Id)).SelectMany(group => group.DeviceIds).ToHashSet();
    }

    public ValueTask<IReadOnlyList<DeviceTag>> ListTagsAsync(Guid tenantId, Guid? deviceId, CancellationToken cancellationToken = default) =>
        store.ListTagsAsync(tenantId, deviceId, cancellationToken);

    public async ValueTask<DeviceTag> UpsertTagAsync(
        Guid tenantId,
        Guid deviceId,
        string key,
        string value,
        CancellationToken cancellationToken = default)
    {
        var tag = DeviceTag.Create(tenantId, deviceId, key, value, timeProvider.GetUtcNow());
        await store.UpsertTagAsync(tag, cancellationToken);
        return tag;
    }

    public ValueTask<bool> RemoveTagAsync(Guid tenantId, Guid deviceId, string key, CancellationToken cancellationToken = default) =>
        store.RemoveTagAsync(tenantId, deviceId, key.Trim(), cancellationToken);

    private static void EnsureRevision(DeviceGroup group, long expectedRevision)
    {
        if (expectedRevision != group.Revision)
        {
            throw new DomainRuleException("fleet.group_revision_conflict", "设备分组已被其他操作修改，请刷新后重试。");
        }
    }

    private static void EnsureValidParent(IReadOnlyList<DeviceGroup> groups, Guid groupId, Guid? parentGroupId)
    {
        if (parentGroupId is null) return;
        if (parentGroupId == groupId)
            throw new DomainRuleException("fleet.group_parent_invalid", "分组不能选择自己作为上级。");

        var byId = groups.ToDictionary(group => group.Id);
        if (!byId.TryGetValue(parentGroupId.Value, out var parent))
            throw new DomainRuleException("fleet.group_parent_not_found", "上级分组不存在或不属于当前租户。");

        var depth = 1;
        var visited = new HashSet<Guid> { groupId };
        var cursor = parent;
        while (true)
        {
            if (!visited.Add(cursor.Id))
                throw new DomainRuleException("fleet.group_cycle", "分组层级不能形成循环。");
            if (depth >= MaxGroupDepth)
                throw new DomainRuleException("fleet.group_depth_exceeded", $"设备分组最多支持 {MaxGroupDepth} 级。");
            if (cursor.ParentGroupId is not Guid nextId) break;
            if (!byId.TryGetValue(nextId, out var next))
                throw new DomainRuleException("fleet.group_parent_not_found", "上级分组链不完整。");
            cursor = next;
            depth++;
        }
    }
}
