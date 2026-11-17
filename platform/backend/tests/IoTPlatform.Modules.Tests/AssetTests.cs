using IoTPlatform.Adapters.InMemory;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Assets;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class AssetTests
{
    [Fact]
    public async Task Physical_hierarchy_and_rack_units_are_enforced()
    {
        var tenantId = Guid.NewGuid();
        var service = new AssetService(new InMemoryAssetStore(), new SystemIdGenerator(), TimeProvider.System);
        var site = await service.CreateNodeAsync(
            tenantId, 0, null, AssetNodeKind.Site, "SITE-A", "A 园区", null, null);
        var room = await service.CreateNodeAsync(
            tenantId, 1, site.Id, AssetNodeKind.Room, "ROOM-101", "101 机房", null, null);
        var rack = await service.CreateNodeAsync(
            tenantId, 2, room.Id, AssetNodeKind.Rack, "RACK-A01", "A01 机柜", null, 42);

        var first = await service.PlaceDeviceAsync(tenantId, Guid.NewGuid(), 3, rack.Id, 10, 2);
        var conflict = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.PlaceDeviceAsync(tenantId, Guid.NewGuid(), 4, rack.Id, 11, 1));

        Assert.Equal("assets.rack_position_conflict", conflict.ErrorCode);
        Assert.Equal(10, first.StartUnit);
        var snapshot = await service.LoadAsync(tenantId);
        Assert.Equal(4, snapshot.Revision);
        Assert.Equal(3, snapshot.Nodes.Count);
        Assert.Single(snapshot.Placements);
    }

    [Fact]
    public async Task Import_accepts_child_first_rows_and_commits_atomically_once()
    {
        var tenantId = Guid.NewGuid();
        var store = new InMemoryAssetStore();
        var service = new AssetService(store, new SystemIdGenerator(), TimeProvider.System);
        var package = new AssetImportPackage(
            "1.0",
            [
                new("Rack", "RACK-A01", "A01 机柜", "ROOM-101", null, 42),
                new("Room", "ROOM-101", "101 机房", "SITE-A", null, null),
                new("Site", "SITE-A", "A 园区", null, null, null),
            ],
            []);

        var plan = await service.PreviewImportAsync(tenantId, package, new Dictionary<string, Guid>());
        var committed = await service.CommitImportAsync(tenantId, plan.Id);
        var replayed = await service.CommitImportAsync(tenantId, plan.Id);

        Assert.Equal(AssetImportPlanStatus.Completed, committed.Status);
        Assert.Equal(committed, replayed);
        var snapshot = await service.LoadAsync(tenantId);
        Assert.Equal(1, snapshot.Revision);
        Assert.Equal(3, snapshot.Nodes.Count);
        AssetRules.EnsureTopology(snapshot.Nodes);
    }

    [Fact]
    public async Task Import_plan_expires_and_detects_catalogue_changes()
    {
        var tenantId = Guid.NewGuid();
        var time = new MutableTimeProvider(new DateTimeOffset(2026, 10, 17, 8, 0, 0, TimeSpan.Zero));
        var service = new AssetService(new InMemoryAssetStore(), new SystemIdGenerator(), time);
        var package = new AssetImportPackage(
            "1.0",
            [new("Site", "SITE-A", "A 园区", null, null, null)],
            []);

        var stale = await service.PreviewImportAsync(tenantId, package, new Dictionary<string, Guid>());
        await service.CreateNodeAsync(tenantId, 0, null, AssetNodeKind.Site, "SITE-B", "B 园区", null, null);
        var revisionError = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.CommitImportAsync(tenantId, stale.Id));
        Assert.Equal("assets.catalogue_revision_conflict", revisionError.ErrorCode);

        var fresh = await service.PreviewImportAsync(tenantId, package, new Dictionary<string, Guid>());
        time.Advance(TimeSpan.FromMinutes(31));
        var expiryError = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.CommitImportAsync(tenantId, fresh.Id));
        Assert.Equal("assets.import_plan_expired", expiryError.ErrorCode);
    }

    [Fact]
    public async Task Import_preview_returns_all_row_and_field_issues_without_writing()
    {
        var tenantId = Guid.NewGuid();
        var service = new AssetService(new InMemoryAssetStore(), new SystemIdGenerator(), TimeProvider.System);
        var package = new AssetImportPackage(
            "1.0",
            [
                new("Unknown", "BAD-KIND", "Bad kind", null, null, null),
                new("Site", "SITE-A", "A site", "NOT-ALLOWED", null, null),
                new("Room", "ROOM-101", "Room 101", "MISSING-SITE", null, null),
            ],
            [
                new("missing-device-1", "MISSING-NODE", null, null),
                new("missing-device-2", "MISSING-NODE", null, null),
            ]);

        var error = await Assert.ThrowsAsync<AssetImportValidationException>(async () =>
            await service.PreviewImportAsync(tenantId, package, new Dictionary<string, Guid>()));

        Assert.Equal(5, error.Issues.Count);
        Assert.Contains(error.Issues, item => item.Section == "nodes" && item.Row == 1 && item.Field == "kind");
        Assert.Contains(error.Issues, item => item.Section == "nodes" && item.Row == 3 && item.Field == "parentCode");
        Assert.Equal(2, error.Issues.Count(item => item.Section == "placements" && item.Field == "deviceExternalId"));
        Assert.Empty((await service.LoadAsync(tenantId)).Nodes);
    }

    [Fact]
    public async Task Node_with_children_or_devices_cannot_be_deleted()
    {
        var tenantId = Guid.NewGuid();
        var service = new AssetService(new InMemoryAssetStore(), new SystemIdGenerator(), TimeProvider.System);
        var site = await service.CreateNodeAsync(
            tenantId, 0, null, AssetNodeKind.Site, "SITE-A", "A 园区", null, null);
        _ = await service.CreateNodeAsync(
            tenantId, 1, site.Id, AssetNodeKind.Room, "ROOM-101", "101 机房", null, null);

        var error = await Assert.ThrowsAsync<DomainRuleException>(async () =>
            await service.DeleteNodeAsync(tenantId, site.Id, site.Revision, 2));

        Assert.Equal("assets.node_has_children", error.ErrorCode);
    }

    private sealed class MutableTimeProvider(DateTimeOffset value) : TimeProvider
    {
        private DateTimeOffset _value = value;

        public override DateTimeOffset GetUtcNow() => _value;

        public void Advance(TimeSpan valueToAdd) => _value += valueToAdd;
    }
}
