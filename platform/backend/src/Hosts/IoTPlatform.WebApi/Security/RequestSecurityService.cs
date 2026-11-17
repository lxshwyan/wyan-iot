using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Audit;
using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.WebApi;

internal sealed class RequestSecurityService(
    IActorContext actorContext,
    TenantAccessService tenantAccess,
    AuditService audit)
{
    public ActorPrincipal GetActor() => actorContext.GetRequiredActor();

    public async ValueTask<ActorPrincipal> AuthorizeAsync(
        HttpContext context,
        Guid tenantId,
        string action,
        string resourceType,
        Guid? resourceId = null,
        CancellationToken cancellationToken = default)
    {
        var actor = GetActor();
        try
        {
            await tenantAccess.EnsureAuthorizedAsync(
                actor,
                tenantId,
                action,
                resourceType,
                resourceId,
                cancellationToken);
            return actor;
        }
        catch (AccessDeniedException)
        {
            await RecordAsync(
                context,
                actor,
                tenantId,
                action,
                resourceType,
                resourceId,
                AuditOutcome.Denied,
                "authorization denied",
                cancellationToken);
            throw;
        }
    }

    public async ValueTask<ActorPrincipal> RequirePlatformAdministratorAsync(
        HttpContext context,
        string action,
        string resourceType,
        CancellationToken cancellationToken = default)
    {
        var actor = GetActor();
        if (actor.IsPlatformAdministrator)
        {
            return actor;
        }

        await RecordAsync(
            context,
            actor,
            null,
            action,
            resourceType,
            null,
            AuditOutcome.Denied,
            "platform administrator required",
            cancellationToken);
        throw new AccessDeniedException(
            "access.platform_administrator_required",
            "该操作仅允许平台管理员执行。");
    }

    public ValueTask RecordSucceededAsync(
        HttpContext context,
        ActorPrincipal actor,
        Guid? tenantId,
        string action,
        string resourceType,
        Guid? resourceId,
        string? summary,
        CancellationToken cancellationToken = default) =>
        RecordAsync(
            context,
            actor,
            tenantId,
            action,
            resourceType,
            resourceId,
            AuditOutcome.Succeeded,
            summary,
            cancellationToken);

    private ValueTask RecordAsync(
        HttpContext context,
        ActorPrincipal actor,
        Guid? tenantId,
        string action,
        string resourceType,
        Guid? resourceId,
        AuditOutcome outcome,
        string? summary,
        CancellationToken cancellationToken) =>
        audit.RecordAsync(
            tenantId,
            actor.SubjectId,
            action,
            resourceType,
            resourceId,
            outcome,
            context.TraceIdentifier,
            context.Connection.RemoteIpAddress?.ToString(),
            summary,
            cancellationToken);
}
