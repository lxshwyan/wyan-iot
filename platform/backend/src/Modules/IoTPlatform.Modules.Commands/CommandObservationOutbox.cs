using System.Security.Cryptography;
using System.Text;

namespace IoTPlatform.Modules.Commands;

public enum CommandObservationStatus : short { Pending = 1, Processed = 2, DeadLetter = 3 }

public sealed record CommandObservation(
    Guid Id,
    Guid TenantId,
    Guid CommandId,
    DeviceCommand Command,
    CommandObservationStatus Status,
    int AttemptCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? ProcessedAt,
    string? LastError,
    long Revision);

public interface ICommandResultObserver
{
    ValueTask OnUpdatedAsync(DeviceCommand command, CancellationToken cancellationToken = default);
}

public interface ICommandResultNotificationHandler
{
    ValueTask HandleAsync(DeviceCommand command, CancellationToken cancellationToken = default);
}

public interface ICommandObservationStore
{
    ValueTask EnqueueAsync(CommandObservation observation, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<CommandObservation>> ClaimDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateAsync(CommandObservation observation, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<int> DeleteProcessedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default);
}

public interface ICommandStateCommitter
{
    ValueTask<bool> TryCommitAsync(
        DeviceCommand command,
        long expectedRevision,
        CancellationToken cancellationToken = default);
}

public sealed class NullCommandResultObserver : ICommandResultObserver
{
    public ValueTask OnUpdatedAsync(DeviceCommand command, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}

public sealed class DirectCommandResultObserver(ICommandResultNotificationHandler handler) : ICommandResultObserver
{
    public ValueTask OnUpdatedAsync(DeviceCommand command, CancellationToken cancellationToken = default) =>
        handler.HandleAsync(command, cancellationToken);
}

public sealed class ObservingCommandStateCommitter(
    ICommandStore store,
    ICommandResultObserver observer) : ICommandStateCommitter
{
    public async ValueTask<bool> TryCommitAsync(
        DeviceCommand command,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        if (!await store.TryUpdateAsync(command, expectedRevision, cancellationToken)) return false;
        await observer.OnUpdatedAsync(command, cancellationToken);
        return true;
    }
}

public sealed class CommandOutboxObserver(ICommandObservationStore store, TimeProvider timeProvider) : ICommandResultObserver
{
    public ValueTask OnUpdatedAsync(DeviceCommand command, CancellationToken cancellationToken = default)
    {
        return store.EnqueueAsync(Create(command, timeProvider.GetUtcNow()), cancellationToken);
    }

    public static CommandObservation Create(DeviceCommand command, DateTimeOffset now)
    {
        var identity = SHA256.HashData(Encoding.UTF8.GetBytes($"{command.Id:N}:{command.Revision}"));
        return new CommandObservation(
            new Guid(identity.AsSpan(0, 16)), command.TenantId, command.Id, command,
            CommandObservationStatus.Pending, 0, now, now, null, null, 0);
    }
}

public sealed class CommandObservationDispatcher(
    ICommandObservationStore store,
    ICommandResultNotificationHandler handler,
    TimeProvider timeProvider)
{
    public async ValueTask<int> DispatchDueAsync(int limit, CancellationToken cancellationToken = default)
    {
        var items = await store.ClaimDueAsync(timeProvider.GetUtcNow(), Math.Clamp(limit, 1, 1_000), cancellationToken);
        var processed = 0;
        foreach (var item in items)
        {
            try
            {
                await handler.HandleAsync(item.Command, cancellationToken);
                var updated = item with
                {
                    Status = CommandObservationStatus.Processed,
                    AttemptCount = item.AttemptCount + 1,
                    ProcessedAt = timeProvider.GetUtcNow(),
                    LastError = null,
                    Revision = item.Revision + 1,
                };
                if (await store.TryUpdateAsync(updated, item.Revision, cancellationToken)) processed++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception)
            {
                var attempts = item.AttemptCount + 1;
                var updated = item with
                {
                    Status = attempts >= 10 ? CommandObservationStatus.DeadLetter : CommandObservationStatus.Pending,
                    AttemptCount = attempts,
                    NextAttemptAt = timeProvider.GetUtcNow().AddSeconds(Math.Min(900, Math.Pow(2, Math.Clamp(attempts, 1, 10)))),
                    LastError = exception.Message.Length <= 2_000 ? exception.Message : exception.Message[..2_000],
                    Revision = item.Revision + 1,
                };
                await store.TryUpdateAsync(updated, item.Revision, cancellationToken);
            }
        }
        return processed;
    }
}
