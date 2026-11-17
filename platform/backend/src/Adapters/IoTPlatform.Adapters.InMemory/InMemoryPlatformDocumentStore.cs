using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryPlatformDocumentStore : IPlatformDocumentStore
{
    private readonly object _gate = new();
    private readonly Dictionary<(Guid Tenant, string Kind, Guid Id), PlatformDocument> _rows = [];

    public ValueTask<PlatformDocument?> FindAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default)
    {
        lock (_gate) return ValueTask.FromResult(_rows.GetValueOrDefault((tenantId, kind, id)));
    }

    public ValueTask<PlatformDocumentPage> QueryAsync(Guid? tenantId, string kind, PlatformDocumentQuery query, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var rows = _rows.Values.Where(row => row.Kind == kind && (tenantId == null || row.TenantId == tenantId)
                && (query.ExcludedIds == null || !query.ExcludedIds.Contains(row.Id))
                && (query.ExcludedParentIds == null || row.ParentId == null || !query.ExcludedParentIds.Contains(row.ParentId.Value))
                && (query.ParentId == null || row.ParentId == query.ParentId)
                && (query.State == null || row.State == query.State)
                && (query.DueBefore == null || row.DueAt <= query.DueBefore)
                && (query.DueAfter == null || row.DueAt >= query.DueAfter)
                && (string.IsNullOrWhiteSpace(query.Search) || row.Name.Contains(query.Search, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(row => query.DueBefore == null ? DateTimeOffset.MinValue : row.DueAt)
                .ThenByDescending(row => row.UpdatedAt).ThenBy(row => row.Id).ToArray();
            var selected = rows.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).Select(row => query.DataProjection switch
            {
                null => row,
                "Summary" => row with { Data = row.Data.TryGetProperty("summary", out var summary) ? summary.Clone() : DocumentData.Write(new { }) },
                "None" => row with { Data = DocumentData.Write(new { }) },
                _ => throw new ArgumentOutOfRangeException(nameof(query))
            }).ToArray();
            return ValueTask.FromResult(new PlatformDocumentPage(selected, rows.Length));
        }
    }

    public ValueTask<bool> TrySaveAsync(PlatformDocument document, long expectedRevision, CancellationToken cancellationToken = default)
    {
        document.Validate(expectedRevision);
        lock (_gate)
        {
            var key = (document.TenantId, document.Kind, document.Id);
            if ((_rows.GetValueOrDefault(key)?.Revision ?? 0) != expectedRevision) return ValueTask.FromResult(false);
            _rows[key] = document with { Data = document.Data.Clone() };
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryDeleteAsync(Guid tenantId, string kind, Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var key = (tenantId, kind, id);
            return ValueTask.FromResult(_rows.GetValueOrDefault(key)?.Revision == expectedRevision && _rows.Remove(key));
        }
    }
}
