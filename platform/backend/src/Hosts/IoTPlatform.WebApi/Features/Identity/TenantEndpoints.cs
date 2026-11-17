using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Contracts.Tenancy;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal static class TenantEndpoints
{
    public static IEndpointRouteBuilder MapTenantEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/tenants").WithTags("Tenancy");

        endpoints.MapGet("/api/v1/account", (RequestSecurityService security) =>
        {
            var actor = security.GetActor();
            return Results.Ok(new { subjectId = actor.SubjectId, displayName = actor.DisplayName, platformAdministrator = actor.IsPlatformAdministrator });
        }).WithTags("Identity").WithName("GetCurrentAccount");

        group.MapGet("/{tenantId:guid}/capabilities", async (
            Guid tenantId, TenantAccessService access, RequestSecurityService security, CancellationToken cancellationToken) =>
            Results.Ok(new { permissions = await access.GetCapabilitiesAsync(security.GetActor(), tenantId, cancellationToken) }))
            .WithName("GetCurrentTenantCapabilities");

        group.MapGet("/", async (
            TenantService tenants,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = security.GetActor();
            var result = await tenants.ListAsync(actor, cancellationToken);
            return Results.Ok(result.Select(ToResponse));
        }).WithName("ListTenants");

        group.MapPost("/", async (
            CreateTenantRequest request,
            HttpContext context,
            TenantService tenants,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.RequirePlatformAdministratorAsync(
                context,
                PlatformActions.AccessManage,
                "tenant",
                cancellationToken);
            var ownerSubjectId = string.IsNullOrWhiteSpace(request.OwnerSubjectId)
                ? actor.SubjectId
                : request.OwnerSubjectId;
            var tenant = await tenants.CreateAsync(request.Name, ownerSubjectId, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenant.Id,
                PlatformActions.AccessManage,
                "tenant",
                tenant.Id,
                "tenant created",
                cancellationToken);
            return Results.Created($"/api/v1/tenants/{tenant.Id}", ToResponse(tenant));
        }).WithName("CreateTenant");

        group.MapPut("/{tenantId:guid}/members/{subjectId}", async (
            Guid tenantId,
            string subjectId,
            UpsertTenantMembershipRequest request,
            HttpContext context,
            ITenantAccessStore store,
            IdentityDirectoryService identityDirectory,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "tenant-membership",
                cancellationToken: cancellationToken);
            if (!Enum.TryParse<TenantRole>(request.Role, true, out var role)
                || !Enum.IsDefined(role))
            {
                throw new DomainRuleException("membership.role_invalid", "租户角色无效。");
            }

            var existing = await store.FindMembershipAsync(tenantId, subjectId, cancellationToken);
            if (existing is null
                && await identityDirectory.FindAsync(subjectId, cancellationToken) is null)
            {
                throw new DomainRuleException(
                    "membership.identity_not_found",
                    "所选账号尚未登录过平台，无法加入租户。");
            }

            if (existing is { Role: TenantRole.Owner, Active: true }
                && (role != TenantRole.Owner || !request.Active))
            {
                var memberships = await store.ListMembershipsAsync(tenantId, cancellationToken);
                var hasAnotherActiveOwner = memberships.Any(item =>
                    item.Active
                    && item.Role == TenantRole.Owner
                    && !string.Equals(item.SubjectId, subjectId, StringComparison.Ordinal));
                if (!hasAnotherActiveOwner)
                {
                    throw new DomainRuleException(
                        "membership.last_owner_required",
                        "租户必须至少保留一个启用状态的所有者。");
                }
            }

            var membership = TenantMembership.Create(
                tenantId,
                subjectId,
                role,
                existing?.CreatedAt ?? timeProvider.GetUtcNow()) with
            {
                Active = request.Active,
            };
            await store.UpsertMembershipAsync(membership, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.AccessManage,
                "tenant-membership",
                null,
                $"membership updated for {membership.SubjectId}",
                cancellationToken);
            return Results.Ok(ToResponse(membership));
        }).WithName("UpsertTenantMembership");

        group.MapGet("/{tenantId:guid}/members", async (
            Guid tenantId,
            HttpContext context,
            ITenantAccessStore store,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "tenant-membership",
                cancellationToken: cancellationToken);
            return Results.Ok((await store.ListMembershipsAsync(tenantId, cancellationToken)).Select(ToResponse));
        }).WithName("ListTenantMemberships");

        group.MapGet("/{tenantId:guid}/identity-directory", async (
            Guid tenantId,
            string? search,
            int? limit,
            HttpContext context,
            IdentityDirectoryService identityDirectory,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "tenant-membership",
                cancellationToken: cancellationToken);
            var entries = await identityDirectory.SearchAsync(search, limit ?? 50, cancellationToken);
            return Results.Ok(entries.Select(ToResponse));
        }).WithName("SearchIdentityDirectory");

        group.MapGet("/{tenantId:guid}/access-catalog", async (
            Guid tenantId,
            HttpContext context,
            AccessCatalogService catalog,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "resource-grant",
                cancellationToken: cancellationToken);
            return Results.Ok(await catalog.BuildAsync(tenantId, cancellationToken));
        }).WithName("GetAccessCatalog");

        group.MapPost("/{tenantId:guid}/grants", async (
            Guid tenantId,
            CreateResourceGrantRequest request,
            HttpContext context,
            ITenantAccessStore store,
            AccessCatalogService catalog,
            IIdGenerator idGenerator,
            TimeProvider timeProvider,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "resource-grant",
                cancellationToken: cancellationToken);
            if (await store.FindMembershipAsync(tenantId, request.SubjectId, cancellationToken) is null)
            {
                throw new DomainRuleException(
                    "grant.membership_not_found",
                    "授权主体不是该租户成员。");
            }

            if (!Enum.TryParse<GrantEffect>(request.Effect, true, out var effect)
                || !Enum.IsDefined(effect))
            {
                throw new DomainRuleException("grant.effect_invalid", "授权效果无效。");
            }

            await catalog.ValidateAsync(
                tenantId,
                request.Action,
                request.ResourceType,
                request.ResourceId,
                cancellationToken);

            var grant = ResourceGrant.Create(
                idGenerator.NewGuid(),
                tenantId,
                request.SubjectId,
                request.ResourceType,
                request.ResourceId,
                request.Action,
                effect,
                timeProvider.GetUtcNow());
            await store.AddGrantAsync(grant, cancellationToken);
            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.AccessManage,
                "resource-grant",
                grant.Id,
                $"{grant.Effect} {grant.Action} for {grant.SubjectId}",
                cancellationToken);
            return Results.Created(
                $"/api/v1/tenants/{tenantId}/grants/{grant.Id}",
                ToResponse(grant));
        }).WithName("CreateResourceGrant");

        group.MapGet("/{tenantId:guid}/grants", async (
            Guid tenantId,
            HttpContext context,
            ITenantAccessStore store,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "resource-grant",
                cancellationToken: cancellationToken);
            return Results.Ok((await store.ListAllGrantsAsync(tenantId, cancellationToken)).Select(ToResponse));
        }).WithName("ListResourceGrants");

        group.MapDelete("/{tenantId:guid}/grants/{grantId:guid}", async (
            Guid tenantId,
            Guid grantId,
            HttpContext context,
            ITenantAccessStore store,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            var actor = await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AccessManage,
                "resource-grant",
                grantId,
                cancellationToken);
            if (!await store.RemoveGrantAsync(tenantId, grantId, cancellationToken))
            {
                throw new ResourceNotFoundException("grant.not_found", "资源授权不存在。");
            }

            await security.RecordSucceededAsync(
                context,
                actor,
                tenantId,
                PlatformActions.AccessManage,
                "resource-grant",
                grantId,
                "resource grant removed",
                cancellationToken);
            return Results.NoContent();
        }).WithName("RemoveResourceGrant");

        group.MapGet("/{tenantId:guid}/audit", async (
            Guid tenantId,
            int? limit,
            HttpContext context,
            IAuditStore store,
            RequestSecurityService security,
            CancellationToken cancellationToken) =>
        {
            await security.AuthorizeAsync(
                context,
                tenantId,
                PlatformActions.AuditRead,
                "audit-event",
                cancellationToken: cancellationToken);
            var events = await store.ListRecentAsync(
                tenantId,
                Math.Clamp(limit ?? 100, 1, 500),
                cancellationToken);
            return Results.Ok(events.Select(ToResponse));
        }).WithName("ListAuditEvents");

        return endpoints;
    }

    private static TenantResponse ToResponse(Tenant tenant) =>
        new(tenant.Id, tenant.Name, tenant.Status.ToString(), tenant.CreatedAt);

    private static TenantMembershipResponse ToResponse(TenantMembership membership) =>
        new(
            membership.TenantId,
            membership.SubjectId,
            membership.Role.ToString(),
            membership.Active,
            membership.CreatedAt);

    private static IdentityDirectoryEntryResponse ToResponse(IdentityDirectoryEntry entry) =>
        new(
            entry.SubjectId,
            entry.DisplayName,
            entry.FirstSeenAt,
            entry.LastSeenAt);

    private static ResourceGrantResponse ToResponse(ResourceGrant grant) =>
        new(
            grant.Id,
            grant.TenantId,
            grant.SubjectId,
            grant.ResourceType,
            grant.ResourceId,
            grant.Action,
            grant.Effect.ToString(),
            grant.CreatedAt);

    private static AuditEventResponse ToResponse(AuditEvent auditEvent) =>
        new(
            auditEvent.Id,
            auditEvent.TenantId,
            auditEvent.ActorSubjectId,
            auditEvent.Action,
            auditEvent.ResourceType,
            auditEvent.ResourceId,
            auditEvent.Outcome.ToString(),
            auditEvent.TraceId,
            auditEvent.SourceIp,
            auditEvent.Summary,
            auditEvent.OccurredAt);
}
