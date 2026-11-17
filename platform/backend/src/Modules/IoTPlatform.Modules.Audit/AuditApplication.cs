using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Modules.Audit;

public interface IAuditStore
{
    ValueTask AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<AuditEvent>> ListRecentAsync(
        Guid tenantId,
        int limit,
        CancellationToken cancellationToken = default);
}

public sealed class AuditService(
    IAuditStore store,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    public ValueTask RecordAsync(
        Guid? tenantId,
        string actorSubjectId,
        string action,
        string resourceType,
        Guid? resourceId,
        AuditOutcome outcome,
        string traceId,
        string? sourceIp,
        string? summary,
        CancellationToken cancellationToken = default) =>
        store.AppendAsync(
            AuditEvent.Create(
                idGenerator.NewGuid(),
                tenantId,
                actorSubjectId,
                action,
                resourceType,
                resourceId,
                outcome,
                traceId,
                sourceIp,
                summary,
                timeProvider.GetUtcNow()),
            cancellationToken);
}
