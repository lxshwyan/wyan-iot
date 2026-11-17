namespace IoTPlatform.Modules.Telemetry;

// The persistent adapter commits deduplication, latest/shadow, history and the observation outbox together.
public interface ITelemetryWriteUnitOfWork
{
    ValueTask<T> ExecuteAsync<T>(Func<CancellationToken, ValueTask<T>> operation, CancellationToken cancellationToken);
}
