using IoTPlatform.Modules.Tenancy;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryIdentityDirectoryStore : IIdentityDirectoryStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, IdentityDirectoryEntry> _entries = new(StringComparer.Ordinal);

    public ValueTask ObserveAsync(
        IdentityDirectoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            _entries[entry.SubjectId] = _entries.TryGetValue(entry.SubjectId, out var current)
                ? entry with { FirstSeenAt = current.FirstSeenAt }
                : entry;
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<IdentityDirectoryEntry?> FindAsync(
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_entries.GetValueOrDefault(subjectId));
        }
    }

    public ValueTask<IReadOnlyList<IdentityDirectoryEntry>> SearchAsync(
        string? query,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var normalized = query?.Trim();
            var entries = _entries.Values.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                entries = entries.Where(item =>
                    item.SubjectId.Contains(normalized, StringComparison.OrdinalIgnoreCase)
                    || item.DisplayName.Contains(normalized, StringComparison.OrdinalIgnoreCase));
            }

            return ValueTask.FromResult<IReadOnlyList<IdentityDirectoryEntry>>(
                entries
                    .OrderByDescending(item => item.LastSeenAt)
                    .ThenBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .Take(limit)
                    .ToArray());
        }
    }
}
