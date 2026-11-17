using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Fleet;

public sealed record DeviceGroup(
    Guid Id,
    Guid TenantId,
    Guid? ParentGroupId,
    string Name,
    string? Description,
    IReadOnlySet<Guid> DeviceIds,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long Revision)
{
    public static DeviceGroup Create(
        Guid id,
        Guid tenantId,
        Guid? parentGroupId,
        string name,
        string? description,
        DateTimeOffset now) =>
        new(
            EnsureIdentifier(id, "fleet.group_identifier_required"),
            EnsureIdentifier(tenantId, "fleet.tenant_identifier_required"),
            NormalizeParentGroupId(id, parentGroupId),
            NormalizeName(name),
            NormalizeDescription(description),
            new HashSet<Guid>(),
            now,
            now,
            1);

    public DeviceGroup ReplaceDetails(Guid? parentGroupId, string name, string? description, DateTimeOffset now) =>
        this with
        {
            ParentGroupId = NormalizeParentGroupId(Id, parentGroupId),
            Name = NormalizeName(name),
            Description = NormalizeDescription(description),
            UpdatedAt = now,
            Revision = Revision + 1,
        };

    public DeviceGroup ReplaceMembers(IEnumerable<Guid> deviceIds, DateTimeOffset now)
    {
        var normalized = deviceIds.ToHashSet();
        if (normalized.Count > 10_000 || normalized.Contains(Guid.Empty))
        {
            throw new DomainRuleException("fleet.group_members_invalid", "设备分组最多包含 10,000 个有效设备标识。");
        }

        return this with
        {
            DeviceIds = normalized,
            UpdatedAt = now,
            Revision = Revision + 1,
        };
    }

    private static Guid EnsureIdentifier(Guid value, string code) =>
        value != Guid.Empty ? value : throw new DomainRuleException(code, "标识不能为空。");

    private static Guid? NormalizeParentGroupId(Guid id, Guid? parentGroupId)
    {
        if (parentGroupId == Guid.Empty || parentGroupId == id)
        {
            throw new DomainRuleException("fleet.group_parent_invalid", "上级分组不能为空标识，也不能是当前分组。");
        }

        return parentGroupId;
    }

    private static string NormalizeName(string value)
    {
        var normalized = value.Trim();
        return normalized.Length is > 0 and <= 128
            ? normalized
            : throw new DomainRuleException("fleet.group_name_invalid", "分组名称长度必须在 1 到 128 之间。");
    }

    private static string? NormalizeDescription(string? value)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrEmpty(normalized)) return null;
        return normalized.Length <= 500
            ? normalized
            : throw new DomainRuleException("fleet.group_description_invalid", "分组说明不能超过 500 个字符。");
    }
}

public sealed record DeviceTag(
    Guid TenantId,
    Guid DeviceId,
    string Key,
    string Value,
    DateTimeOffset UpdatedAt)
{
    public static DeviceTag Create(Guid tenantId, Guid deviceId, string key, string value, DateTimeOffset now)
    {
        if (tenantId == Guid.Empty || deviceId == Guid.Empty)
        {
            throw new DomainRuleException("fleet.tag_identifier_required", "租户和设备标识不能为空。");
        }

        var normalizedKey = key.Trim();
        var normalizedValue = value.Trim();
        if (normalizedKey.Length is < 1 or > 64 || normalizedKey.Any(character =>
            !(char.IsLetterOrDigit(character) || character is '.' or '_' or '-')))
        {
            throw new DomainRuleException("fleet.tag_key_invalid", "标签键只能包含字母、数字、点、下划线和短横线，长度为 1 到 64。");
        }

        if (normalizedValue.Length is < 1 or > 256)
        {
            throw new DomainRuleException("fleet.tag_value_invalid", "标签值长度必须在 1 到 256 之间。");
        }

        return new DeviceTag(tenantId, deviceId, normalizedKey, normalizedValue, now);
    }
}
