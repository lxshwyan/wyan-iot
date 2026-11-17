using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Modules.Tenancy;

public interface ITenantAccessStore
{
    ValueTask CreateTenantWithOwnerAsync(
        Tenant tenant,
        TenantMembership owner,
        CancellationToken cancellationToken = default);

    ValueTask AddTenantAsync(Tenant tenant, CancellationToken cancellationToken = default);

    ValueTask<Tenant?> FindTenantAsync(Guid tenantId, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<Tenant>> ListTenantsAsync(
        string subjectId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<Tenant>> ListAllTenantsAsync(
        CancellationToken cancellationToken = default);

    ValueTask UpsertMembershipAsync(
        TenantMembership membership,
        CancellationToken cancellationToken = default);

    ValueTask<TenantMembership?> FindMembershipAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<TenantMembership>> ListMembershipsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    ValueTask AddGrantAsync(ResourceGrant grant, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ResourceGrant>> ListGrantsAsync(
        Guid tenantId,
        string subjectId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ResourceGrant>> ListAllGrantsAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    ValueTask<bool> RemoveGrantAsync(
        Guid tenantId,
        Guid grantId,
        CancellationToken cancellationToken = default);
}

public sealed class TenantService(
    ITenantAccessStore store,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    public async ValueTask<Tenant> CreateAsync(
        string name,
        string ownerSubjectId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var tenant = Tenant.Create(idGenerator.NewGuid(), name, now);
        await store.CreateTenantWithOwnerAsync(
            tenant,
            TenantMembership.Create(tenant.Id, ownerSubjectId, TenantRole.Owner, now),
            cancellationToken);
        return tenant;
    }

    public async ValueTask<Tenant> GetRequiredAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        await store.FindTenantAsync(tenantId, cancellationToken)
        ?? throw new ResourceNotFoundException("tenant.not_found", "租户不存在。");

    public ValueTask<IReadOnlyList<Tenant>> ListAsync(
        ActorPrincipal actor,
        CancellationToken cancellationToken = default) =>
        actor.IsPlatformAdministrator
            ? store.ListAllTenantsAsync(cancellationToken)
            : store.ListTenantsAsync(actor.SubjectId, cancellationToken);
}

public sealed class TenantAccessService(ITenantAccessStore store)
{
    public async ValueTask<IReadOnlyList<ResourceCapability>> GetCapabilitiesAsync(ActorPrincipal actor, Guid tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = await store.FindTenantAsync(tenantId, cancellationToken)
            ?? throw new ResourceNotFoundException("tenant.not_found", "租户不存在。");
        if (tenant.Status != TenantStatus.Active) throw new AccessDeniedException("access.tenant_suspended", "租户已停用。");
        var membership = await store.FindMembershipAsync(tenantId, actor.SubjectId, cancellationToken);
        if (!actor.IsPlatformAdministrator && membership is not { Active: true })
            throw new AccessDeniedException("access.tenant_denied", "当前主体无权访问该租户。");
        var grants = await store.ListGrantsAsync(tenantId, actor.SubjectId, cancellationToken);
        return PlatformPermissionCatalog.List().SelectMany(definition => definition.ResourceTypes
            .Where(resource =>
            {
                if (actor.IsPlatformAdministrator) return true;
                if (definition.Action == "runtime.manage") return false;
                var matching = grants.Where(grant => Matches(grant.Action, definition.Action) && Matches(grant.ResourceType, resource) && grant.ResourceId is null).ToArray();
                return !matching.Any(grant => grant.Effect == GrantEffect.Deny)
                    && (matching.Any(grant => grant.Effect == GrantEffect.Allow) || RoleAllows(membership!.Role, definition.Action));
            }).Select(resource => new ResourceCapability(definition.Action, resource))).ToArray();
    }

    public async ValueTask EnsureAuthorizedAsync(
        ActorPrincipal actor,
        Guid tenantId,
        string action,
        string resourceType,
        Guid? resourceId = null,
        CancellationToken cancellationToken = default)
    {
        var tenant = await store.FindTenantAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            throw new ResourceNotFoundException("tenant.not_found", "租户不存在。");
        }

        if (tenant.Status != TenantStatus.Active)
        {
            throw new AccessDeniedException("access.tenant_suspended", "租户已停用。");
        }

        if (actor.IsPlatformAdministrator)
        {
            return;
        }

        if (action == "runtime.manage") throw new AccessDeniedException("driver.platform_admin_required", "网关代码管理仅限平台管理员。");
        var membership = await store.FindMembershipAsync(tenantId, actor.SubjectId, cancellationToken);
        if (membership is null || !membership.Active)
        {
            throw new AccessDeniedException("access.tenant_denied", "当前主体无权访问该租户。");
        }

        var grants = await store.ListGrantsAsync(tenantId, actor.SubjectId, cancellationToken);
        var matching = grants.Where(grant =>
            Matches(grant.Action, action)
            && Matches(grant.ResourceType, resourceType)
            && (grant.ResourceId is null || grant.ResourceId == resourceId));

        if (matching.Any(grant => grant.Effect == GrantEffect.Deny))
        {
            throw new AccessDeniedException("access.explicitly_denied", "该资源操作已被显式拒绝。");
        }

        if (matching.Any(grant => grant.Effect == GrantEffect.Allow)
            || RoleAllows(membership.Role, action))
        {
            return;
        }

        throw new AccessDeniedException("access.action_denied", "当前主体无权执行该操作。");
    }

    public async ValueTask<IReadOnlySet<Guid>> GetDeniedResourceIdsAsync(ActorPrincipal actor, Guid tenantId,
        string action, string resourceType, CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedAsync(actor, tenantId, action, resourceType, cancellationToken: cancellationToken);
        if (actor.IsPlatformAdministrator) return new HashSet<Guid>();
        return (await store.ListGrantsAsync(tenantId, actor.SubjectId, cancellationToken))
            .Where(grant => grant.Effect == GrantEffect.Deny && grant.ResourceId is not null
                && Matches(grant.Action, action) && Matches(grant.ResourceType, resourceType))
            .Select(grant => grant.ResourceId!.Value).ToHashSet();
    }

    private static bool Matches(string pattern, string value) =>
        pattern == "*" || string.Equals(pattern, value, StringComparison.Ordinal);

    private static bool RoleAllows(TenantRole role, string action) => role switch
    {
        TenantRole.Owner => true,
        TenantRole.Administrator => true,
        TenantRole.Operator => action is PlatformActions.ProductsRead
            or PlatformActions.DevicesRead
            or PlatformActions.DevicesWrite
            or PlatformActions.AssetsRead
            or PlatformActions.AssetsManage
            or PlatformActions.TelemetryRead
            or PlatformActions.ShadowWrite
            or PlatformActions.RulesManage
            or PlatformActions.AlarmsRead
            or PlatformActions.AlarmsManage
            or PlatformActions.OperationsRead
            or PlatformActions.OperationsHandle
            or PlatformActions.CommandsExecute
            or PlatformActions.DiagnosticsRead
            or PlatformActions.DiagnosticsCapture
            or PlatformActions.VideoRead
            or PlatformActions.VideoManage
            or PlatformActions.VideoPlay
            or PlatformActions.DashboardRead
            or PlatformActions.DashboardWrite,
        TenantRole.Viewer => action is PlatformActions.ProductsRead
            or PlatformActions.DevicesRead
            or PlatformActions.AssetsRead
            or PlatformActions.TelemetryRead
            or PlatformActions.AlarmsRead
            or PlatformActions.OperationsRead
            or PlatformActions.VideoRead
            or PlatformActions.VideoPlay
            or PlatformActions.DashboardRead,
        _ => false,
    };
}

public sealed record ResourceCapability(string Action, string ResourceType);
