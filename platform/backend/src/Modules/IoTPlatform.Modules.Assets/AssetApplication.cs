using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Assets;

public enum AssetImportAction
{
    Create = 1,
    Preserve = 2,
}

public enum AssetImportPlanStatus
{
    Prepared = 1,
    Completed = 2,
}

public sealed record AssetImportNodeRequest(
    string Kind,
    string Code,
    string Name,
    string? ParentCode,
    string? Description,
    int? RackUnits);

public sealed record AssetImportPlacementRequest(
    string DeviceExternalId,
    string NodeCode,
    int? StartUnit,
    int? UnitHeight);

public sealed record AssetImportPackage(
    string SchemaVersion,
    IReadOnlyList<AssetImportNodeRequest> Nodes,
    IReadOnlyList<AssetImportPlacementRequest> Placements);

public sealed record AssetImportIssue(
    string Section,
    int Row,
    string Field,
    string ErrorCode,
    string Message);

public sealed class AssetImportValidationException(IReadOnlyList<AssetImportIssue> issues)
    : Exception($"资产导入预检发现 {issues.Count} 个问题，请修正后重试。")
{
    public IReadOnlyList<AssetImportIssue> Issues { get; } = issues;
}

public sealed record AssetImportNodePlan(AssetImportAction Action, AssetNode Node);

public sealed record AssetImportPlacementPlan(
    AssetImportAction Action,
    string DeviceExternalId,
    AssetPlacement Placement);

public sealed record AssetImportPlan(
    Guid Id,
    Guid TenantId,
    AssetImportPlanStatus Status,
    long ExpectedCatalogueRevision,
    IReadOnlyList<AssetImportNodePlan> Nodes,
    IReadOnlyList<AssetImportPlacementPlan> Placements,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? CompletedAt)
{
    public AssetImportPlan Complete(DateTimeOffset now) => this with
    {
        Status = AssetImportPlanStatus.Completed,
        CompletedAt = now,
    };
}

public sealed record AssetCatalogueSnapshot(
    Guid TenantId,
    long Revision,
    IReadOnlyList<AssetNode> Nodes,
    IReadOnlyList<AssetPlacement> Placements);

public interface IAssetStore
{
    ValueTask<AssetCatalogueSnapshot> LoadAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<bool> TryAddNodeAsync(AssetNode node, long expectedCatalogueRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateNodeAsync(AssetNode node, long expectedNodeRevision, long expectedCatalogueRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryDeleteNodeAsync(Guid tenantId, Guid nodeId, long expectedNodeRevision, long expectedCatalogueRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpsertPlacementAsync(AssetPlacement placement, long expectedCatalogueRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryRemovePlacementAsync(Guid tenantId, Guid deviceId, long expectedPlacementRevision, long expectedCatalogueRevision, CancellationToken cancellationToken = default);
    ValueTask AddImportPlanAsync(AssetImportPlan plan, CancellationToken cancellationToken = default);
    ValueTask<AssetImportPlan?> FindImportPlanAsync(Guid tenantId, Guid planId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AssetImportPlan>> ListImportPlansAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<AssetImportPlan> CommitImportPlanAsync(Guid tenantId, Guid planId, DateTimeOffset now, CancellationToken cancellationToken = default);
}

public sealed class AssetService(IAssetStore store, IIdGenerator ids, TimeProvider timeProvider)
{
    public ValueTask<AssetCatalogueSnapshot> LoadAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        store.LoadAsync(tenantId, cancellationToken);

    public ValueTask<IReadOnlyList<AssetImportPlan>> ListImportPlansAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListImportPlansAsync(tenantId, cancellationToken);

    public async ValueTask<AssetNode> CreateNodeAsync(
        Guid tenantId,
        long expectedCatalogueRevision,
        Guid? parentId,
        AssetNodeKind kind,
        string code,
        string name,
        string? description,
        int? rackUnits,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var node = AssetNode.Create(ids.NewGuid(), tenantId, parentId, kind, code, name, description, rackUnits, now);
        var snapshot = await store.LoadAsync(tenantId, cancellationToken);
        EnsureExpectedRevision(snapshot, expectedCatalogueRevision);
        AssetRules.EnsureTopology([.. snapshot.Nodes, node]);
        if (!await store.TryAddNodeAsync(node, expectedCatalogueRevision, cancellationToken))
            ThrowCatalogueConflict();
        return node;
    }

    public async ValueTask<AssetNode> UpdateNodeAsync(
        Guid tenantId,
        Guid nodeId,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        Guid? parentId,
        string code,
        string name,
        string? description,
        int? rackUnits,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await store.LoadAsync(tenantId, cancellationToken);
        EnsureExpectedRevision(snapshot, expectedCatalogueRevision);
        var current = snapshot.Nodes.SingleOrDefault(node => node.Id == nodeId)
            ?? throw new ResourceNotFoundException("assets.node_not_found", "资产节点不存在。");
        if (current.Revision != expectedNodeRevision)
            throw new DomainRuleException("assets.node_revision_conflict", "资产节点已被其他操作修改，请刷新后重试。");

        var updated = current.Replace(parentId, code, name, description, rackUnits, timeProvider.GetUtcNow());
        var nodes = snapshot.Nodes.Select(node => node.Id == nodeId ? updated : node).ToArray();
        AssetRules.EnsureTopology(nodes);
        AssetRules.EnsurePlacements(nodes, snapshot.Placements);
        if (!await store.TryUpdateNodeAsync(updated, expectedNodeRevision, expectedCatalogueRevision, cancellationToken))
            ThrowCatalogueConflict();
        return updated;
    }

    public async ValueTask DeleteNodeAsync(
        Guid tenantId,
        Guid nodeId,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await store.LoadAsync(tenantId, cancellationToken);
        EnsureExpectedRevision(snapshot, expectedCatalogueRevision);
        var current = snapshot.Nodes.SingleOrDefault(node => node.Id == nodeId)
            ?? throw new ResourceNotFoundException("assets.node_not_found", "资产节点不存在。");
        if (current.Revision != expectedNodeRevision)
            throw new DomainRuleException("assets.node_revision_conflict", "资产节点已被其他操作修改，请刷新后重试。");
        if (snapshot.Nodes.Any(node => node.ParentId == nodeId))
            throw new DomainRuleException("assets.node_has_children", "请先移除子节点，再删除当前资产。");
        if (snapshot.Placements.Any(placement => placement.NodeId == nodeId))
            throw new DomainRuleException("assets.node_has_devices", "请先解绑节点中的设备，再删除当前资产。");
        if (!await store.TryDeleteNodeAsync(tenantId, nodeId, expectedNodeRevision, expectedCatalogueRevision, cancellationToken))
            ThrowCatalogueConflict();
    }

    public async ValueTask<AssetPlacement> PlaceDeviceAsync(
        Guid tenantId,
        Guid deviceId,
        long expectedCatalogueRevision,
        Guid nodeId,
        int? startUnit,
        int? unitHeight,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await store.LoadAsync(tenantId, cancellationToken);
        EnsureExpectedRevision(snapshot, expectedCatalogueRevision);
        var node = snapshot.Nodes.SingleOrDefault(item => item.Id == nodeId)
            ?? throw new ResourceNotFoundException("assets.node_not_found", "资产节点不存在。");
        var current = snapshot.Placements.SingleOrDefault(item => item.DeviceId == deviceId);
        var placement = current is null
            ? AssetPlacement.Create(tenantId, deviceId, node, startUnit, unitHeight, timeProvider.GetUtcNow())
            : current.Replace(node, startUnit, unitHeight, timeProvider.GetUtcNow());
        var placements = snapshot.Placements.Where(item => item.DeviceId != deviceId).Append(placement).ToArray();
        AssetRules.EnsurePlacements(snapshot.Nodes, placements);
        if (!await store.TryUpsertPlacementAsync(placement, expectedCatalogueRevision, cancellationToken))
            ThrowCatalogueConflict();
        return placement;
    }

    public async ValueTask RemovePlacementAsync(
        Guid tenantId,
        Guid deviceId,
        long expectedPlacementRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await store.LoadAsync(tenantId, cancellationToken);
        EnsureExpectedRevision(snapshot, expectedCatalogueRevision);
        var placement = snapshot.Placements.SingleOrDefault(item => item.DeviceId == deviceId)
            ?? throw new ResourceNotFoundException("assets.placement_not_found", "设备尚未绑定物理位置。");
        if (placement.Revision != expectedPlacementRevision)
            throw new DomainRuleException("assets.placement_revision_conflict", "设备位置已被其他操作修改，请刷新后重试。");
        if (!await store.TryRemovePlacementAsync(tenantId, deviceId, expectedPlacementRevision, expectedCatalogueRevision, cancellationToken))
            ThrowCatalogueConflict();
    }

    public async ValueTask<AssetImportPlan> PreviewImportAsync(
        Guid tenantId,
        AssetImportPackage package,
        IReadOnlyDictionary<string, Guid> deviceIdsByExternalId,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(package.SchemaVersion?.Trim(), "1.0", StringComparison.Ordinal))
            throw new DomainRuleException("assets.import_schema_unsupported", "资产导入仅支持 schemaVersion 1.0。");
        if (package.Nodes is null || package.Placements is null)
            throw new DomainRuleException("assets.import_collections_required", "资产导入必须包含 nodes 和 placements 数组。");
        if (package.Nodes.Count is < 1 or > 500 || package.Placements.Count > 1000)
            throw new DomainRuleException("assets.import_size_invalid", "单次导入需包含 1 到 500 个节点，设备绑定不能超过 1,000 条。");

        var snapshot = await store.LoadAsync(tenantId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var issues = new List<AssetImportIssue>();
        var nodePlans = BuildNodePlans(tenantId, package.Nodes, snapshot, now, issues);
        var finalNodes = snapshot.Nodes.Concat(nodePlans.Where(plan => plan.Action == AssetImportAction.Create).Select(plan => plan.Node)).ToArray();
        var placementPlans = BuildPlacementPlans(
            tenantId, package.Placements, deviceIdsByExternalId, finalNodes, snapshot.Placements, now, issues);
        if (issues.Count > 0)
            throw new AssetImportValidationException(issues);

        AssetRules.EnsureTopology(finalNodes);
        var changedDeviceIds = placementPlans.Where(plan => plan.Action == AssetImportAction.Create).Select(plan => plan.Placement.DeviceId).ToHashSet();
        var finalPlacements = snapshot.Placements.Where(item => !changedDeviceIds.Contains(item.DeviceId))
            .Concat(placementPlans.Where(plan => plan.Action == AssetImportAction.Create).Select(plan => plan.Placement))
            .ToArray();
        AssetRules.EnsurePlacements(finalNodes, finalPlacements);

        var plan = new AssetImportPlan(
            ids.NewGuid(), tenantId, AssetImportPlanStatus.Prepared, snapshot.Revision,
            nodePlans, placementPlans, now, now.AddMinutes(30), null);
        await store.AddImportPlanAsync(plan, cancellationToken);
        return plan;
    }

    public ValueTask<AssetImportPlan> CommitImportAsync(
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken = default) =>
        store.CommitImportPlanAsync(tenantId, planId, timeProvider.GetUtcNow(), cancellationToken);

    private List<AssetImportNodePlan> BuildNodePlans(
        Guid tenantId,
        IReadOnlyList<AssetImportNodeRequest> requests,
        AssetCatalogueSnapshot snapshot,
        DateTimeOffset now,
        List<AssetImportIssue> issues)
    {
        var plans = new List<AssetImportNodePlan>(requests.Count);
        var knownByCode = snapshot.Nodes.ToDictionary(node => node.Code, StringComparer.OrdinalIgnoreCase);
        var packageCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<PendingImportNode>(requests.Count);
        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];
            if (!Enum.TryParse<AssetNodeKind>(request.Kind, true, out var kind) || !Enum.IsDefined(kind))
            {
                AddIssue(issues, "nodes", index + 1, "kind", "assets.import_kind_invalid", $"资产 {request.Code} 的节点类型无效。");
                continue;
            }

            AssetNode prototype;
            try
            {
                prototype = AssetNode.Create(
                    ids.NewGuid(), tenantId, null, kind, request.Code ?? string.Empty,
                    request.Name ?? string.Empty, request.Description, request.RackUnits, now);
            }
            catch (DomainRuleException exception)
            {
                AddIssue(issues, "nodes", index + 1, FieldForNodeError(exception.ErrorCode), exception.ErrorCode, exception.Message);
                continue;
            }

            if (!packageCodes.Add(prototype.Code))
            {
                AddIssue(issues, "nodes", index + 1, "code", "assets.import_code_duplicate", $"资产编码 {prototype.Code} 在导入文件中重复出现。");
                continue;
            }

            var parentCode = request.ParentCode?.Trim().ToUpperInvariant();
            if (kind == AssetNodeKind.Site && !string.IsNullOrEmpty(parentCode))
            {
                AddIssue(issues, "nodes", index + 1, "parentCode", "assets.import_site_parent_invalid", $"园区 {prototype.Code} 不能设置父资产。");
                continue;
            }
            if (kind != AssetNodeKind.Site && string.IsNullOrEmpty(parentCode))
            {
                AddIssue(issues, "nodes", index + 1, "parentCode", "assets.import_parent_required", $"资产 {prototype.Code} 必须填写父资产编码。");
                continue;
            }

            pending.Add(new PendingImportNode(index, prototype, parentCode));
        }

        while (pending.Count > 0)
        {
            var resolvedInPass = false;
            for (var index = pending.Count - 1; index >= 0; index--)
            {
                var pendingNode = pending[index];
                AssetNode? parent = null;
                if (pendingNode.Prototype.Kind != AssetNodeKind.Site
                    && !knownByCode.TryGetValue(pendingNode.ParentCode!, out parent))
                {
                    continue;
                }

                var expectedParentKind = pendingNode.Prototype.Kind == AssetNodeKind.Room
                    ? AssetNodeKind.Site
                    : AssetNodeKind.Room;
                if (parent is not null && parent.Kind != expectedParentKind)
                {
                    AddIssue(
                        issues, "nodes", pendingNode.SourceIndex + 1, "parentCode", "assets.import_parent_invalid",
                        $"资产 {pendingNode.Prototype.Code} 的父节点类型不符合 {pendingNode.Prototype.Kind} 层级要求。");
                    pending.RemoveAt(index);
                    resolvedInPass = true;
                    continue;
                }

                var candidate = pendingNode.Prototype with { ParentId = parent?.Id };
                if (knownByCode.TryGetValue(candidate.Code, out var existing))
                {
                    if (existing.Kind != candidate.Kind
                        || existing.ParentId != candidate.ParentId
                        || existing.RackUnits != candidate.RackUnits
                        || !string.Equals(existing.Name, candidate.Name, StringComparison.Ordinal)
                        || !string.Equals(existing.Description, candidate.Description, StringComparison.Ordinal))
                    {
                        AddIssue(
                            issues, "nodes", pendingNode.SourceIndex + 1, "code", "assets.import_node_conflict",
                            $"资产编码 {candidate.Code} 已存在且定义不同。");
                    }
                    else
                    {
                        plans.Add(new AssetImportNodePlan(AssetImportAction.Preserve, existing));
                    }
                }
                else
                {
                    plans.Add(new AssetImportNodePlan(AssetImportAction.Create, candidate));
                    knownByCode.Add(candidate.Code, candidate);
                }

                pending.RemoveAt(index);
                resolvedInPass = true;
            }

            if (!resolvedInPass)
            {
                foreach (var pendingNode in pending.OrderBy(item => item.SourceIndex))
                {
                    AddIssue(
                        issues, "nodes", pendingNode.SourceIndex + 1, "parentCode", "assets.import_parent_not_found",
                        $"资产 {pendingNode.Prototype.Code} 的父编码不存在或形成循环引用。");
                }
                pending.Clear();
            }
        }

        return plans;
    }

    private static List<AssetImportPlacementPlan> BuildPlacementPlans(
        Guid tenantId,
        IReadOnlyList<AssetImportPlacementRequest> requests,
        IReadOnlyDictionary<string, Guid> deviceIdsByExternalId,
        IReadOnlyCollection<AssetNode> nodes,
        IReadOnlyCollection<AssetPlacement> existingPlacements,
        DateTimeOffset now,
        List<AssetImportIssue> issues)
    {
        var plans = new List<AssetImportPlacementPlan>(requests.Count);
        var nodesByCode = nodes.ToDictionary(node => node.Code, StringComparer.OrdinalIgnoreCase);
        var placementsByDevice = existingPlacements.ToDictionary(item => item.DeviceId);
        var acceptedPlacements = existingPlacements.ToList();
        var seenDevices = new HashSet<Guid>();
        for (var index = 0; index < requests.Count; index++)
        {
            var request = requests[index];
            var externalId = request.DeviceExternalId?.Trim() ?? string.Empty;
            if (!deviceIdsByExternalId.TryGetValue(externalId, out var deviceId))
            {
                AddIssue(issues, "placements", index + 1, "deviceExternalId", "assets.import_device_not_found", $"设备 {externalId} 不存在于当前租户。");
                continue;
            }
            if (!seenDevices.Add(deviceId))
            {
                AddIssue(issues, "placements", index + 1, "deviceExternalId", "assets.import_device_duplicate", $"设备 {externalId} 在导入文件中重复出现。");
                continue;
            }
            if (!nodesByCode.TryGetValue(request.NodeCode?.Trim() ?? string.Empty, out var node))
            {
                AddIssue(issues, "placements", index + 1, "nodeCode", "assets.import_node_not_found", $"设备 {externalId} 的资产编码不存在。");
                continue;
            }

            AssetPlacement candidate;
            try
            {
                candidate = AssetPlacement.Create(tenantId, deviceId, node, request.StartUnit, request.UnitHeight, now);
            }
            catch (DomainRuleException exception)
            {
                AddIssue(issues, "placements", index + 1, FieldForPlacementError(exception.ErrorCode), exception.ErrorCode, exception.Message);
                continue;
            }
            if (placementsByDevice.TryGetValue(deviceId, out var existing))
            {
                if (existing.NodeId != candidate.NodeId
                    || existing.StartUnit != candidate.StartUnit
                    || existing.UnitHeight != candidate.UnitHeight)
                {
                    AddIssue(
                        issues, "placements", index + 1, "nodeCode", "assets.import_placement_conflict",
                        $"设备 {externalId} 已绑定其他物理位置。");
                    continue;
                }
                plans.Add(new AssetImportPlacementPlan(AssetImportAction.Preserve, externalId, existing));
            }
            else
            {
                try
                {
                    AssetRules.EnsurePlacements(nodes, acceptedPlacements.Append(candidate).ToArray());
                }
                catch (DomainRuleException exception)
                {
                    AddIssue(issues, "placements", index + 1, "startUnit", exception.ErrorCode, exception.Message);
                    continue;
                }
                plans.Add(new AssetImportPlacementPlan(AssetImportAction.Create, externalId, candidate));
                acceptedPlacements.Add(candidate);
            }
        }
        return plans;
    }

    private static void EnsureExpectedRevision(AssetCatalogueSnapshot snapshot, long expectedRevision)
    {
        if (snapshot.Revision != expectedRevision) ThrowCatalogueConflict();
    }

    private static void ThrowCatalogueConflict() =>
        throw new DomainRuleException("assets.catalogue_revision_conflict", "资产目录已变化，请刷新后重试。");

    private static void AddIssue(
        List<AssetImportIssue> issues,
        string section,
        int row,
        string field,
        string errorCode,
        string message) => issues.Add(new AssetImportIssue(section, row, field, errorCode, message));

    private static string FieldForNodeError(string errorCode) => errorCode switch
    {
        "assets.code_invalid" => "code",
        "assets.name_invalid" => "name",
        "assets.description_invalid" => "description",
        "assets.rack_units_invalid" or "assets.rack_units_not_allowed" => "rackUnits",
        _ => "node",
    };

    private static string FieldForPlacementError(string errorCode) => errorCode switch
    {
        "assets.rack_position_required" or "assets.rack_position_out_of_range" => "startUnit",
        "assets.rack_position_not_allowed" => "startUnit",
        _ => "placement",
    };

    private sealed record PendingImportNode(
        int SourceIndex,
        AssetNode Prototype,
        string? ParentCode);
}
