using IoTPlatform.Modules.Audit;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlAuditStore(ISqlSugarClient database) : IAuditStore
{
    public ValueTask AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default) =>
        new(database.Insertable(ToRecord(auditEvent)).ExecuteCommandAsync(cancellationToken));

    public async ValueTask<IReadOnlyList<AuditEvent>> ListRecentAsync(
        Guid tenantId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        var records = await database.Queryable<AuditEventRecord>()
            .Where(auditEvent => auditEvent.TenantId == tenantId)
            .OrderByDescending(auditEvent => auditEvent.OccurredAt)
            .Take(limit)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    private static AuditEventRecord ToRecord(AuditEvent auditEvent) => new()
    {
        Id = auditEvent.Id,
        TenantId = auditEvent.TenantId,
        ActorSubjectId = auditEvent.ActorSubjectId,
        Action = auditEvent.Action,
        ResourceType = auditEvent.ResourceType,
        ResourceId = auditEvent.ResourceId,
        Outcome = (short)auditEvent.Outcome,
        TraceId = auditEvent.TraceId,
        SourceIp = auditEvent.SourceIp,
        Summary = auditEvent.Summary,
        OccurredAt = auditEvent.OccurredAt,
    };

    private static AuditEvent ToDomain(AuditEventRecord record) => new(
        record.Id,
        record.TenantId,
        record.ActorSubjectId,
        record.Action,
        record.ResourceType,
        record.ResourceId,
        (AuditOutcome)record.Outcome,
        record.TraceId,
        record.SourceIp,
        record.Summary,
        record.OccurredAt);
}
