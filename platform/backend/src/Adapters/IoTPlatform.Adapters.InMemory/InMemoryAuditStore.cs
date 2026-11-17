using IoTPlatform.Modules.Audit;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryAuditStore : IAuditStore
{
    private readonly Lock _lock = new();
    private readonly List<AuditEvent> _events = [];

    public ValueTask AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _events.Add(auditEvent);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<AuditEvent>> ListRecentAsync(
        Guid tenantId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (limit is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<AuditEvent>>(
                _events
                    .Where(auditEvent => auditEvent.TenantId == tenantId)
                    .OrderByDescending(auditEvent => auditEvent.OccurredAt)
                    .Take(limit)
                    .ToArray());
        }
    }
}
