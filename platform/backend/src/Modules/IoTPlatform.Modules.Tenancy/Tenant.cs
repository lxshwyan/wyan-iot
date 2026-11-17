using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Tenancy;

public enum TenantStatus
{
    Active = 1,
    Suspended = 2,
}

public sealed record Tenant(
    Guid Id,
    string Name,
    TenantStatus Status,
    DateTimeOffset CreatedAt)
{
    public static Tenant Create(Guid id, string name, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty)
        {
            throw new DomainRuleException("tenant.id_required", "租户标识不能为空。");
        }

        var normalizedName = name.Trim();
        if (normalizedName.Length is 0 or > 128)
        {
            throw new DomainRuleException("tenant.name_invalid", "租户名称长度必须在 1 到 128 之间。");
        }

        return new Tenant(id, normalizedName, TenantStatus.Active, createdAt);
    }
}

public enum TenantRole
{
    Owner = 1,
    Administrator = 2,
    Operator = 3,
    Viewer = 4,
}

public sealed record TenantMembership(
    Guid TenantId,
    string SubjectId,
    TenantRole Role,
    bool Active,
    DateTimeOffset CreatedAt)
{
    public static TenantMembership Create(
        Guid tenantId,
        string subjectId,
        TenantRole role,
        DateTimeOffset createdAt)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainRuleException("membership.tenant_required", "租户标识不能为空。");
        }

        var normalizedSubject = subjectId.Trim();
        if (normalizedSubject.Length is 0 or > 200)
        {
            throw new DomainRuleException("membership.subject_invalid", "用户主体标识长度必须在 1 到 200 之间。");
        }

        if (!Enum.IsDefined(role))
        {
            throw new DomainRuleException("membership.role_invalid", "租户角色无效。");
        }

        return new TenantMembership(tenantId, normalizedSubject, role, Active: true, createdAt);
    }
}
