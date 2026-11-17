using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.BuildingBlocks.Application;

// Durable configuration and work records. Modules own the schema inside Data.
public sealed record PlatformDocument(Guid Id, Guid TenantId, string Kind, string Name, string State,
    DateTimeOffset? DueAt, JsonElement Data, long Revision, DateTimeOffset UpdatedAt, Guid? ParentId = null)
{
    public PlatformDocument Validate(long expectedRevision)
    {
        if (Id == Guid.Empty || TenantId == Guid.Empty || Kind.Length is < 1 or > 80
            || Kind.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || Name.Length > 200
            || State.Length is < 1 or > 40 || Revision != expectedRevision + 1 || expectedRevision < 0
            || Data.ValueKind != JsonValueKind.Object || Data.GetRawText().Length > 8_000_000)
            throw new DomainRuleException("document.invalid", "记录格式或修订号无效。");
        return this;
    }
}

public sealed record PlatformDocumentQuery(int Page = 1, int PageSize = 20, string? Search = null,
    string? State = null, DateTimeOffset? DueBefore = null, Guid? ParentId = null, IReadOnlySet<Guid>? ExcludedIds = null, IReadOnlySet<Guid>? ExcludedParentIds = null, string? DataProjection = null, DateTimeOffset? DueAfter = null);
public sealed record PlatformDocumentPage(IReadOnlyList<PlatformDocument> Items, int Total);

public interface IPlatformDocumentStore
{
    ValueTask<PlatformDocument?> FindAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default);
    ValueTask<PlatformDocumentPage> QueryAsync(Guid? tenantId, string kind, PlatformDocumentQuery query, CancellationToken cancellationToken = default);
    ValueTask<bool> TrySaveAsync(PlatformDocument document, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<bool> TryDeleteAsync(Guid tenantId, string kind, Guid id, long expectedRevision, CancellationToken cancellationToken = default);
}
