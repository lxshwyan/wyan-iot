namespace IoTPlatform.Modules.Commands;

public sealed record CommandHistoryQuery(Guid TenantId, bool Batches, Guid? DeviceId, Guid? ProfileId,
    DateTimeOffset? From, DateTimeOffset? To, string Status, string Search,
    IReadOnlySet<Guid> DeniedDevices, IReadOnlySet<Guid> DeniedRecords, int Page, int PageSize);

public sealed record CommandHistoryRow(Guid Id, string CommandType, string Status, DateTimeOffset CreatedAt,
    Guid? DeviceId = null, string? ResultCode = null, int? AttemptCount = null, int? MaxAttempts = null,
    string? CorrelationId = null, int? Total = null, int? Succeeded = null, int? Failed = null,
    int? Running = null, int? MaxConcurrency = null);

public sealed record CommandHistoryPage(IReadOnlyList<CommandHistoryRow> Items, int Total, int Running, int Succeeded, int Failed);

public interface ICommandHistoryStore
{
    ValueTask<CommandHistoryPage> QueryAsync(CommandHistoryQuery query, CancellationToken ct);
}
