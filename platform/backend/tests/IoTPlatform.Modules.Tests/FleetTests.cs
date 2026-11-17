using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Fleet;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class FleetTests
{
    [Fact]
    public async Task Group_details_and_members_commit_together_or_remain_unchanged()
    {
        var tenant = Guid.NewGuid(); var device = Guid.NewGuid();
        var service = new FleetService(new InMemoryFleetStore(), new SystemIdGenerator(), TimeProvider.System);
        var group = await service.CreateGroupAsync(tenant, null, "东区", null);
        await Assert.ThrowsAsync<DomainRuleException>(async () => await service.UpdateConfigurationAsync(
            tenant, group.Id, 1, null, "错误变更", null, [Guid.NewGuid()], new HashSet<Guid> { device }));
        var unchanged = await service.GetRequiredGroupAsync(tenant, group.Id);
        Assert.Equal("东区", unchanged.Name); Assert.Equal(1, unchanged.Revision); Assert.Empty(unchanged.DeviceIds);
        var updated = await service.UpdateConfigurationAsync(tenant, group.Id, 1, null, "西区", "温室", [device], new HashSet<Guid> { device });
        Assert.Equal(2, updated.Revision); Assert.Equal("西区", updated.Name); Assert.Equal(device, Assert.Single(updated.DeviceIds));
        await Assert.ThrowsAsync<DomainRuleException>(async () => await service.UpdateConfigurationAsync(
            tenant, group.Id, 1, null, "过期写入", null, [], new HashSet<Guid>()));
        Assert.Equal(updated, await service.GetRequiredGroupAsync(tenant, group.Id));
    }

    [Fact]
    public async Task Groups_are_revisioned_and_validate_tenant_device_scope()
    {
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var service = new FleetService(new InMemoryFleetStore(), new SystemIdGenerator(), TimeProvider.System);
        var created = await service.CreateGroupAsync(tenantId, null, " 一层机房 ", "核心设备");

        var updated = await service.ReplaceMembersAsync(
            tenantId, created.Id, created.Revision, [deviceId], new HashSet<Guid> { deviceId });

        Assert.Equal("一层机房", updated.Name);
        Assert.Contains(deviceId, updated.DeviceIds);
        Assert.Equal(2, updated.Revision);
        var conflict = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.UpdateGroupAsync(tenantId, created.Id, created.Revision, null, "过期写入", null));
        Assert.Equal("fleet.group_revision_conflict", conflict.ErrorCode);
    }

    [Fact]
    public async Task Groups_support_hierarchy_descendant_scope_and_cycle_protection()
    {
        var tenantId = Guid.NewGuid();
        var parentDevice = Guid.NewGuid();
        var childDevice = Guid.NewGuid();
        var service = new FleetService(new InMemoryFleetStore(), new SystemIdGenerator(), TimeProvider.System);
        var parent = await service.CreateGroupAsync(tenantId, null, "华东区域", null);
        var child = await service.CreateGroupAsync(tenantId, parent.Id, "一号现场", null);
        parent = await service.ReplaceMembersAsync(tenantId, parent.Id, parent.Revision, [parentDevice], new HashSet<Guid> { parentDevice });
        child = await service.ReplaceMembersAsync(tenantId, child.Id, child.Revision, [childDevice], new HashSet<Guid> { childDevice });

        var resolved = await service.ResolveDeviceIdsAsync(tenantId, parent.Id, includeDescendants: true);

        Assert.Equal(parent.Id, child.ParentGroupId);
        Assert.True(new HashSet<Guid> { parentDevice, childDevice }.SetEquals(resolved));
        var cycle = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.UpdateGroupAsync(tenantId, parent.Id, parent.Revision, child.Id, parent.Name, parent.Description));
        Assert.Equal("fleet.group_cycle", cycle.ErrorCode);
        var hasChildren = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.DeleteGroupAsync(tenantId, parent.Id));
        Assert.Equal("fleet.group_has_children", hasChildren.ErrorCode);
    }

    [Fact]
    public async Task Tags_are_normalized_upserted_and_removable()
    {
        var tenantId = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        var service = new FleetService(new InMemoryFleetStore(), new SystemIdGenerator(), TimeProvider.System);

        await service.UpsertTagAsync(tenantId, deviceId, " room.floor ", " B1 ");
        await service.UpsertTagAsync(tenantId, deviceId, "room.floor", "B2");

        var tag = Assert.Single(await service.ListTagsAsync(tenantId, deviceId));
        Assert.Equal("room.floor", tag.Key);
        Assert.Equal("B2", tag.Value);
        Assert.True(await service.RemoveTagAsync(tenantId, deviceId, tag.Key));
        Assert.Empty(await service.ListTagsAsync(tenantId, deviceId));
    }
}
