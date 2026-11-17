using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Assets;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryAssetStore : IAssetStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, long> _revisions = [];
    private readonly Dictionary<Guid, AssetNode> _nodes = [];
    private readonly Dictionary<(Guid TenantId, Guid DeviceId), AssetPlacement> _placements = [];
    private readonly Dictionary<Guid, AssetImportPlan> _plans = [];

    public ValueTask<AssetCatalogueSnapshot> LoadAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(Snapshot(tenantId));
    }

    public ValueTask<bool> TryAddNodeAsync(
        AssetNode node,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (Revision(node.TenantId) != expectedCatalogueRevision) return ValueTask.FromResult(false);
            if (_nodes.ContainsKey(node.Id))
                throw new DomainRuleException("assets.identifier_duplicate", "资产标识已存在。");
            EnsureCodeAvailable(node.TenantId, node.Code, null);
            _nodes.Add(node.Id, node);
            Increment(node.TenantId);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryUpdateNodeAsync(
        AssetNode node,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (Revision(node.TenantId) != expectedCatalogueRevision) return ValueTask.FromResult(false);
            if (!_nodes.TryGetValue(node.Id, out var current)
                || current.TenantId != node.TenantId
                || current.Revision != expectedNodeRevision)
            {
                return ValueTask.FromResult(false);
            }
            EnsureCodeAvailable(node.TenantId, node.Code, node.Id);
            var prospective = TenantNodes(node.TenantId).Select(item => item.Id == node.Id ? node : item).ToArray();
            AssetRules.EnsureTopology(prospective);
            AssetRules.EnsurePlacements(prospective, TenantPlacements(node.TenantId));
            _nodes[node.Id] = node;
            Increment(node.TenantId);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryDeleteNodeAsync(
        Guid tenantId,
        Guid nodeId,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (Revision(tenantId) != expectedCatalogueRevision) return ValueTask.FromResult(false);
            if (!_nodes.TryGetValue(nodeId, out var node)
                || node.TenantId != tenantId
                || node.Revision != expectedNodeRevision)
            {
                return ValueTask.FromResult(false);
            }
            if (_nodes.Values.Any(item => item.TenantId == tenantId && item.ParentId == nodeId))
                throw new DomainRuleException("assets.node_has_children", "请先移除子节点，再删除当前资产。");
            if (_placements.Values.Any(item => item.TenantId == tenantId && item.NodeId == nodeId))
                throw new DomainRuleException("assets.node_has_devices", "请先解绑节点中的设备，再删除当前资产。");
            _nodes.Remove(nodeId);
            Increment(tenantId);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryUpsertPlacementAsync(
        AssetPlacement placement,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (Revision(placement.TenantId) != expectedCatalogueRevision) return ValueTask.FromResult(false);
            var prospective = TenantPlacements(placement.TenantId)
                .Where(item => item.DeviceId != placement.DeviceId)
                .Append(placement)
                .ToArray();
            AssetRules.EnsurePlacements(TenantNodes(placement.TenantId), prospective);
            _placements[(placement.TenantId, placement.DeviceId)] = placement;
            Increment(placement.TenantId);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryRemovePlacementAsync(
        Guid tenantId,
        Guid deviceId,
        long expectedPlacementRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (Revision(tenantId) != expectedCatalogueRevision) return ValueTask.FromResult(false);
            var key = (tenantId, deviceId);
            if (!_placements.TryGetValue(key, out var current) || current.Revision != expectedPlacementRevision)
                return ValueTask.FromResult(false);
            _placements.Remove(key);
            Increment(tenantId);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask AddImportPlanAsync(AssetImportPlan plan, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _plans.Add(plan.Id, plan);
        return ValueTask.CompletedTask;
    }

    public ValueTask<AssetImportPlan?> FindImportPlanAsync(
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var plan = _plans.GetValueOrDefault(planId);
            return ValueTask.FromResult(plan?.TenantId == tenantId ? plan : null);
        }
    }

    public ValueTask<IReadOnlyList<AssetImportPlan>> ListImportPlansAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<AssetImportPlan>>(_plans.Values
                .Where(plan => plan.TenantId == tenantId)
                .OrderByDescending(plan => plan.CreatedAt)
                .ToArray());
        }
    }

    public ValueTask<AssetImportPlan> CommitImportPlanAsync(
        Guid tenantId,
        Guid planId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var plan = _plans.GetValueOrDefault(planId);
            if (plan is null || plan.TenantId != tenantId)
                throw new DomainRuleException("assets.import_plan_not_found", "资产导入计划不存在。");
            if (plan.Status == AssetImportPlanStatus.Completed) return ValueTask.FromResult(plan);
            if (plan.ExpiresAt <= now)
                throw new DomainRuleException("assets.import_plan_expired", "资产导入计划已过期，请重新预检。");
            if (Revision(tenantId) != plan.ExpectedCatalogueRevision)
                throw new DomainRuleException("assets.catalogue_revision_conflict", "资产目录已变化，请重新预检。");

            var createdNodes = plan.Nodes.Where(item => item.Action == AssetImportAction.Create).Select(item => item.Node).ToArray();
            var createdPlacements = plan.Placements.Where(item => item.Action == AssetImportAction.Create).Select(item => item.Placement).ToArray();
            var prospectiveNodes = TenantNodes(tenantId).Concat(createdNodes).ToArray();
            var replacedDeviceIds = createdPlacements.Select(item => item.DeviceId).ToHashSet();
            var prospectivePlacements = TenantPlacements(tenantId).Where(item => !replacedDeviceIds.Contains(item.DeviceId))
                .Concat(createdPlacements)
                .ToArray();
            AssetRules.EnsureTopology(prospectiveNodes);
            AssetRules.EnsurePlacements(prospectiveNodes, prospectivePlacements);
            foreach (var node in createdNodes)
            {
                EnsureCodeAvailable(tenantId, node.Code, null);
                _nodes.Add(node.Id, node);
            }
            foreach (var placement in createdPlacements)
                _placements[(tenantId, placement.DeviceId)] = placement;
            if (createdNodes.Length > 0 || createdPlacements.Length > 0) Increment(tenantId);
            var completed = plan.Complete(now);
            _plans[plan.Id] = completed;
            return ValueTask.FromResult(completed);
        }
    }

    private AssetCatalogueSnapshot Snapshot(Guid tenantId) =>
        new(tenantId, Revision(tenantId), TenantNodes(tenantId), TenantPlacements(tenantId));

    private AssetNode[] TenantNodes(Guid tenantId) => _nodes.Values
        .Where(node => node.TenantId == tenantId)
        .OrderBy(node => node.Kind)
        .ThenBy(node => node.Code, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private AssetPlacement[] TenantPlacements(Guid tenantId) => _placements.Values
        .Where(item => item.TenantId == tenantId)
        .OrderBy(item => item.NodeId)
        .ThenBy(item => item.StartUnit)
        .ToArray();

    private long Revision(Guid tenantId) => _revisions.GetValueOrDefault(tenantId);

    private void Increment(Guid tenantId) => _revisions[tenantId] = Revision(tenantId) + 1;

    private void EnsureCodeAvailable(Guid tenantId, string code, Guid? exceptId)
    {
        if (_nodes.Values.Any(node => node.TenantId == tenantId
            && node.Id != exceptId
            && string.Equals(node.Code, code, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainRuleException("assets.code_duplicate", "同一租户内的资产编码不能重复。");
        }
    }
}
