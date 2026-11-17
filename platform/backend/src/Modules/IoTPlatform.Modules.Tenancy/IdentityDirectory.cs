using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Tenancy;

public sealed record IdentityDirectoryEntry(
    string SubjectId,
    string DisplayName,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt)
{
    public static IdentityDirectoryEntry Observe(ActorPrincipal actor, DateTimeOffset now)
    {
        var subjectId = Normalize(actor.SubjectId, 200, "identity_directory.subject_invalid", "身份主体标识无效。");
        var displayName = string.IsNullOrWhiteSpace(actor.DisplayName)
            ? subjectId
            : Normalize(actor.DisplayName, 200, "identity_directory.display_name_invalid", "身份显示名称无效。");
        return new IdentityDirectoryEntry(subjectId, displayName, now, now);
    }

    private static string Normalize(string value, int maximumLength, string code, string message)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 || normalized.Length > maximumLength)
        {
            throw new DomainRuleException(code, message);
        }

        return normalized;
    }
}

public interface IIdentityDirectoryStore
{
    ValueTask ObserveAsync(IdentityDirectoryEntry entry, CancellationToken cancellationToken = default);

    ValueTask<IdentityDirectoryEntry?> FindAsync(
        string subjectId,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<IdentityDirectoryEntry>> SearchAsync(
        string? query,
        int limit,
        CancellationToken cancellationToken = default);
}

public sealed class IdentityDirectoryService(
    IIdentityDirectoryStore store,
    TimeProvider timeProvider)
{
    public ValueTask ObserveAsync(
        ActorPrincipal actor,
        CancellationToken cancellationToken = default) =>
        store.ObserveAsync(
            IdentityDirectoryEntry.Observe(actor, timeProvider.GetUtcNow()),
            cancellationToken);

    public ValueTask<IdentityDirectoryEntry?> FindAsync(
        string subjectId,
        CancellationToken cancellationToken = default) =>
        store.FindAsync(subjectId.Trim(), cancellationToken);

    public ValueTask<IReadOnlyList<IdentityDirectoryEntry>> SearchAsync(
        string? query,
        int limit,
        CancellationToken cancellationToken = default) =>
        store.SearchAsync(query?.Trim(), Math.Clamp(limit, 1, 100), cancellationToken);
}
