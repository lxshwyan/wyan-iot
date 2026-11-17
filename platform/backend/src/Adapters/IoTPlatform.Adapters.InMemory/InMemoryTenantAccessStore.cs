using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryTenantAccessStore : ITenantAccessStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Tenant> _tenants = [];
    private readonly Dictionary<(Guid TenantId, string SubjectId), TenantMembership> _memberships = [];
    private readonly Dictionary<Guid, ResourceGrant> _grants = [];

    public ValueTask CreateTenantWithOwnerAsync(
        Tenant tenant,
        TenantMembership owner,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            EnsureTenantNameAvailable(tenant);
            if (owner.TenantId != tenant.Id || owner.Role != TenantRole.Owner || !owner.Active)
            {
                throw new DomainRuleException("tenant.owner_invalid", "租户创建时必须指定有效的所有者。");
            }

            _tenants.Add(tenant.Id, tenant);
            _memberships.Add((owner.TenantId, owner.SubjectId), owner);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask AddTenantAsync(Tenant tenant, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            EnsureTenantNameAvailable(tenant);
            _tenants.Add(tenant.Id, tenant);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<Tenant>> ListAllTenantsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<Tenant>>(
                _tenants.Values.OrderBy(tenant => tenant.Name).ToArray());
        }
    }

    public ValueTask<Tenant?> FindTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_tenants.GetValueOrDefault(tenantId));
        }
    }

    public ValueTask<IReadOnlyList<Tenant>> ListTenantsAsync(
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var tenantIds = _memberships.Values
                .Where(membership => membership.Active
                    && string.Equals(membership.SubjectId, subjectId, StringComparison.Ordinal))
                .Select(membership => membership.TenantId)
                .ToHashSet();
            return ValueTask.FromResult<IReadOnlyList<Tenant>>(
                _tenants.Values.Where(tenant => tenantIds.Contains(tenant.Id)).ToArray());
        }
    }

    public ValueTask UpsertMembershipAsync(
        TenantMembership membership,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_tenants.ContainsKey(membership.TenantId))
            {
                throw new DomainRuleException("membership.tenant_not_found", "租户不存在。");
            }

            _memberships[(membership.TenantId, membership.SubjectId)] = membership;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<TenantMembership?> FindMembershipAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_memberships.GetValueOrDefault((tenantId, subjectId)));
        }
    }

    public ValueTask<IReadOnlyList<TenantMembership>> ListMembershipsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<TenantMembership>>(
                _memberships.Values
                    .Where(membership => membership.TenantId == tenantId)
                    .OrderBy(membership => membership.SubjectId, StringComparer.Ordinal)
                    .ToArray());
        }
    }

    public ValueTask AddGrantAsync(ResourceGrant grant, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_memberships.ContainsKey((grant.TenantId, grant.SubjectId)))
            {
                throw new DomainRuleException("grant.membership_not_found", "授权主体不是该租户成员。");
            }

            _grants.Add(grant.Id, grant);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<ResourceGrant>> ListGrantsAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<ResourceGrant>>(
                _grants.Values
                    .Where(grant => grant.TenantId == tenantId
                        && string.Equals(grant.SubjectId, subjectId, StringComparison.Ordinal))
                    .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<ResourceGrant>> ListAllGrantsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<ResourceGrant>>(
                _grants.Values
                    .Where(grant => grant.TenantId == tenantId)
                    .OrderBy(grant => grant.SubjectId, StringComparer.Ordinal)
                    .ThenBy(grant => grant.CreatedAt)
                    .ToArray());
        }
    }

    public ValueTask<bool> RemoveGrantAsync(
        Guid tenantId,
        Guid grantId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_grants.TryGetValue(grantId, out var grant) || grant.TenantId != tenantId)
            {
                return ValueTask.FromResult(false);
            }

            return ValueTask.FromResult(_grants.Remove(grantId));
        }
    }

    private void EnsureTenantNameAvailable(Tenant tenant)
    {
        if (_tenants.Values.Any(existing =>
            string.Equals(existing.Name, tenant.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new DomainRuleException("tenant.name_duplicate", "租户名称已存在。");
        }
    }
}
