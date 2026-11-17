using System.Security.Cryptography;
using System.Text;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;

namespace IoTPlatform.Modules.Telemetry;

public enum TelemetryObservationStatus : short
{
    Pending = 1,
    Processed = 2,
    DeadLetter = 3,
}

public sealed record TelemetryObservation(
    Guid Id,
    Guid TenantId,
    string MessageId,
    DeviceMessageEnvelope Message,
    IngestionReceipt Receipt,
    TelemetryObservationStatus Status,
    int AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? ProcessedAt,
    string? LastError,
    long Revision);

public interface ITelemetryObservationStore
{
    ValueTask EnqueueAsync(TelemetryObservation observation, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<TelemetryObservation>> ClaimDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateAsync(TelemetryObservation observation, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<int> DeleteProcessedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default);
}

/// <summary>
/// Persists the post-ingestion notification before an MQTT message is acknowledged. A Web API
/// worker later invokes rules, webhooks and SignalR in the process that owns those capabilities.
/// </summary>
public sealed class TelemetryOutboxObserver(
    ITelemetryObservationStore store,
    TimeProvider timeProvider) : ITelemetryMessageObserver
{
    public ValueTask OnAcceptedAsync(
        DeviceMessageEnvelope message,
        IngestionReceipt receipt,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        return store.EnqueueAsync(new TelemetryObservation(
            CreateId(message.TenantId, message.MessageId),
            message.TenantId,
            message.MessageId,
            message,
            receipt,
            TelemetryObservationStatus.Pending,
            0,
            now,
            now,
            null,
            null,
            0), cancellationToken);
    }

    internal static Guid CreateId(Guid tenantId, string messageId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}:{messageId}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

public sealed class TelemetryObservationDispatcher(
    ITelemetryObservationStore store,
    ITelemetryMessageObserver observer,
    TimeProvider timeProvider)
{
    public const int MaximumAttempts = 10;

    public async ValueTask<int> DispatchDueAsync(int limit, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var due = await store.ClaimDueAsync(now, Math.Clamp(limit, 1, 1_000), cancellationToken);
        var processed = 0;
        foreach (var item in due)
        {
            try
            {
                await observer.OnAcceptedAsync(item.Message, item.Receipt, cancellationToken);
                var completed = item with
                {
                    Status = TelemetryObservationStatus.Processed,
                    AttemptCount = item.AttemptCount + 1,
                    ProcessedAt = timeProvider.GetUtcNow(),
                    LastError = null,
                    Revision = item.Revision + 1,
                };
                if (await store.TryUpdateAsync(completed, item.Revision, cancellationToken)) processed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var attempts = item.AttemptCount + 1;
                var failed = item with
                {
                    Status = attempts >= MaximumAttempts
                        ? TelemetryObservationStatus.DeadLetter
                        : TelemetryObservationStatus.Pending,
                    AttemptCount = attempts,
                    NextAttemptAt = timeProvider.GetUtcNow().Add(Backoff(attempts)),
                    LastError = Truncate(exception.Message, 2_000),
                    Revision = item.Revision + 1,
                };
                await store.TryUpdateAsync(failed, item.Revision, cancellationToken);
            }
        }
        return processed;
    }

    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(900, Math.Pow(2, Math.Clamp(attempt, 1, 10))));

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];
}
