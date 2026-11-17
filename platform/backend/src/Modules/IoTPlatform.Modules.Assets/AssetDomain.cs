using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Assets;

public enum AssetNodeKind
{
    Site = 1,
    Room = 2,
    Rack = 3,
}

public sealed record AssetNode(
    Guid Id,
    Guid TenantId,
    Guid? ParentId,
    AssetNodeKind Kind,
    string Code,
    string Name,
    string? Description,
    int? RackUnits,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static AssetNode Create(
        Guid id,
        Guid tenantId,
        Guid? parentId,
        AssetNodeKind kind,
        string code,
        string name,
        string? description,
        int? rackUnits,
        DateTimeOffset now)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new DomainRuleException("assets.identifier_required", "资产和租户标识不能为空。");

        var normalized = Normalize(kind, code, name, description, rackUnits);
        return new AssetNode(
            id,
            tenantId,
            parentId,
            kind,
            normalized.Code,
            normalized.Name,
            normalized.Description,
            normalized.RackUnits,
            now,
            now,
            1);
    }

    public AssetNode Replace(
        Guid? parentId,
        string code,
        string name,
        string? description,
        int? rackUnits,
        DateTimeOffset now)
    {
        var normalized = Normalize(Kind, code, name, description, rackUnits);
        return this with
        {
            ParentId = parentId,
            Code = normalized.Code,
            Name = normalized.Name,
            Description = normalized.Description,
            RackUnits = normalized.RackUnits,
            UpdatedAt = now,
            Revision = Revision + 1,
        };
    }

    private static (string Code, string Name, string? Description, int? RackUnits) Normalize(
        AssetNodeKind kind,
        string code,
        string name,
        string? description,
        int? rackUnits)
    {
        if (!Enum.IsDefined(kind))
            throw new DomainRuleException("assets.kind_invalid", "资产节点类型无效。");

        var normalizedCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedCode.Length is < 1 or > 64 || normalizedCode.Any(character =>
            !(char.IsLetterOrDigit(character) || character is '.' or '_' or '-')))
        {
            throw new DomainRuleException(
                "assets.code_invalid",
                "资产编码只能包含字母、数字、点、下划线和短横线，长度为 1 到 64。");
        }

        var normalizedName = (name ?? string.Empty).Trim();
        if (normalizedName.Length is < 1 or > 128)
            throw new DomainRuleException("assets.name_invalid", "资产名称长度必须在 1 到 128 之间。");

        var normalizedDescription = description?.Trim();
        if (string.IsNullOrEmpty(normalizedDescription)) normalizedDescription = null;
        if (normalizedDescription?.Length > 500)
            throw new DomainRuleException("assets.description_invalid", "资产说明不能超过 500 个字符。");

        if (kind == AssetNodeKind.Rack)
        {
            if (rackUnits is null or < 1 or > 60)
                throw new DomainRuleException("assets.rack_units_invalid", "机柜容量必须在 1 到 60U 之间。");
        }
        else if (rackUnits is not null)
        {
            throw new DomainRuleException("assets.rack_units_not_allowed", "只有机柜可以设置 U 位容量。");
        }

        return (normalizedCode, normalizedName, normalizedDescription, rackUnits);
    }
}

public sealed record AssetPlacement(
    Guid TenantId,
    Guid DeviceId,
    Guid NodeId,
    int? StartUnit,
    int? UnitHeight,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static AssetPlacement Create(
        Guid tenantId,
        Guid deviceId,
        AssetNode node,
        int? startUnit,
        int? unitHeight,
        DateTimeOffset now) =>
        CreateOrReplace(null, tenantId, deviceId, node, startUnit, unitHeight, now);

    public AssetPlacement Replace(
        AssetNode node,
        int? startUnit,
        int? unitHeight,
        DateTimeOffset now) =>
        CreateOrReplace(this, TenantId, DeviceId, node, startUnit, unitHeight, now);

    private static AssetPlacement CreateOrReplace(
        AssetPlacement? current,
        Guid tenantId,
        Guid deviceId,
        AssetNode node,
        int? startUnit,
        int? unitHeight,
        DateTimeOffset now)
    {
        if (tenantId == Guid.Empty || deviceId == Guid.Empty || node.TenantId != tenantId)
            throw new DomainRuleException("assets.placement_identifier_invalid", "设备、租户或资产节点无效。");

        if (node.Kind == AssetNodeKind.Rack)
        {
            if (startUnit is null or < 1 || unitHeight is null or < 1)
                throw new DomainRuleException("assets.rack_position_required", "机柜设备必须填写起始 U 位和设备高度。");
            if (startUnit.Value + unitHeight.Value - 1 > node.RackUnits)
                throw new DomainRuleException("assets.rack_position_out_of_range", "设备占用范围超出机柜容量。");
        }
        else if (startUnit is not null || unitHeight is not null)
        {
            throw new DomainRuleException("assets.rack_position_not_allowed", "只有绑定机柜时才能填写 U 位。");
        }

        return new AssetPlacement(
            tenantId,
            deviceId,
            node.Id,
            startUnit,
            unitHeight,
            current?.CreatedAt ?? now,
            now,
            (current?.Revision ?? 0) + 1);
    }
}

public static class AssetRules
{
    public static void EnsureTopology(IReadOnlyCollection<AssetNode> nodes)
    {
        var byId = nodes.ToDictionary(node => node.Id);
        if (nodes.GroupBy(node => (node.TenantId, node.Code), new TenantCodeComparer()).Any(group => group.Count() > 1))
            throw new DomainRuleException("assets.code_duplicate", "同一租户内的资产编码不能重复。");

        foreach (var node in nodes)
        {
            switch (node.Kind)
            {
                case AssetNodeKind.Site when node.ParentId is not null:
                    throw new DomainRuleException("assets.site_must_be_root", "园区必须是根节点。");
                case AssetNodeKind.Room:
                    EnsureParent(node, AssetNodeKind.Site, byId, "机房必须属于园区。");
                    break;
                case AssetNodeKind.Rack:
                    EnsureParent(node, AssetNodeKind.Room, byId, "机柜必须属于机房。");
                    break;
            }
        }
    }

    public static void EnsurePlacements(
        IReadOnlyCollection<AssetNode> nodes,
        IReadOnlyCollection<AssetPlacement> placements)
    {
        var byId = nodes.ToDictionary(node => node.Id);
        if (placements.GroupBy(item => (item.TenantId, item.DeviceId)).Any(group => group.Count() > 1))
            throw new DomainRuleException("assets.device_already_placed", "同一设备只能绑定一个物理位置。");

        foreach (var placement in placements)
        {
            if (!byId.TryGetValue(placement.NodeId, out var node) || node.TenantId != placement.TenantId)
                throw new DomainRuleException("assets.node_not_found", "设备绑定的资产节点不存在。");
            _ = placement.Replace(node, placement.StartUnit, placement.UnitHeight, placement.UpdatedAt);
        }

        foreach (var rackGroup in placements.Where(item => item.StartUnit is not null).GroupBy(item => item.NodeId))
        {
            var ordered = rackGroup.OrderBy(item => item.StartUnit).ToArray();
            for (var index = 1; index < ordered.Length; index++)
            {
                var previous = ordered[index - 1];
                var current = ordered[index];
                if (previous.StartUnit!.Value + previous.UnitHeight!.Value - 1 >= current.StartUnit!.Value)
                    throw new DomainRuleException("assets.rack_position_conflict", "机柜 U 位已被其他设备占用。");
            }
        }
    }

    private static void EnsureParent(
        AssetNode node,
        AssetNodeKind expectedKind,
        IReadOnlyDictionary<Guid, AssetNode> byId,
        string message)
    {
        if (node.ParentId is null
            || !byId.TryGetValue(node.ParentId.Value, out var parent)
            || parent.TenantId != node.TenantId
            || parent.Kind != expectedKind)
        {
            throw new DomainRuleException("assets.parent_invalid", message);
        }
    }

    private sealed class TenantCodeComparer : IEqualityComparer<(Guid TenantId, string Code)>
    {
        public bool Equals((Guid TenantId, string Code) x, (Guid TenantId, string Code) y) =>
            x.TenantId == y.TenantId && string.Equals(x.Code, y.Code, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Guid TenantId, string Code) obj) =>
            HashCode.Combine(obj.TenantId, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Code));
    }
}
