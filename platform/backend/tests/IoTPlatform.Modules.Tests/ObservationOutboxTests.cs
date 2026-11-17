using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class ObservationOutboxTests
{
    [Fact]
    public async Task Telemetry_observation_retries_after_handler_failure_and_then_completes()
    {
        var time = new AdjustableTimeProvider(DateTimeOffset.UtcNow);
        var store = new TelemetryStore();
        var handler = new FailOnceTelemetryObserver();
        var observer = new TelemetryOutboxObserver(store, time);
        var message = Message();
        await observer.OnAcceptedAsync(message, new IngestionReceipt(message.MessageId, false, true, false, time.GetUtcNow()));
        var dispatcher = new TelemetryObservationDispatcher(store, handler, time);

        Assert.Equal(0, await dispatcher.DispatchDueAsync(10));
        Assert.Equal(TelemetryObservationStatus.Pending, store.Item!.Status);
        Assert.Equal(1, store.Item.AttemptCount);
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(1, await dispatcher.DispatchDueAsync(10));
        Assert.Equal(TelemetryObservationStatus.Processed, store.Item.Status);
        Assert.Equal(2, store.Item.AttemptCount);
        Assert.Equal(message.MessageId, handler.MessageId);
    }

    [Fact]
    public async Task Command_observation_retries_after_handler_failure_and_then_completes()
    {
        var time = new AdjustableTimeProvider(DateTimeOffset.UtcNow);
        var store = new CommandStore();
        var handler = new FailOnceCommandHandler();
        var command = Command(time.GetUtcNow());
        await new CommandOutboxObserver(store, time).OnUpdatedAsync(command);
        var dispatcher = new CommandObservationDispatcher(store, handler, time);

        Assert.Equal(0, await dispatcher.DispatchDueAsync(10));
        Assert.Equal(CommandObservationStatus.Pending, store.Item!.Status);
        Assert.Equal(1, store.Item.AttemptCount);
        time.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(1, await dispatcher.DispatchDueAsync(10));
        Assert.Equal(CommandObservationStatus.Processed, store.Item.Status);
        Assert.Equal(2, store.Item.AttemptCount);
        Assert.Equal(command.Id, handler.CommandId);
    }

    private static DeviceMessageEnvelope Message() => new(
        "1.0", "outbox-message-1", Guid.NewGuid(), Guid.NewGuid(), null, Guid.NewGuid(), 1,
        DeviceMessageKind.Telemetry, DeviceMessageSource.Simulator, DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow, 1, TelemetryQuality.Good, "outbox-test",
        new Dictionary<string, JsonElement> { ["temperature"] = JsonSerializer.SerializeToElement(23.5) });

    private static DeviceCommand Command(DateTimeOffset now)
    {
        var definition = FunctionDefinition.Create(
            "door.open", "Open", "{}", CommandRiskLevel.High, "device", 5_000,
            OfflineCommandPolicy.Reject, true, false, CommandSuccessCriterion.DeviceAcknowledged);
        return DeviceCommand.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), definition,
            JsonSerializer.SerializeToElement(new { }), "outbox-command-1", "outbox-test", now, null);
    }

    private sealed class AdjustableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan value) => _now = _now.Add(value);
    }

    private sealed class FailOnceTelemetryObserver : ITelemetryMessageObserver
    {
        private bool _fail = true;
        public string? MessageId { get; private set; }
        public ValueTask OnAcceptedAsync(DeviceMessageEnvelope message, IngestionReceipt receipt, CancellationToken cancellationToken = default)
        {
            if (_fail) { _fail = false; throw new IOException("injected telemetry notification failure"); }
            MessageId = message.MessageId;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailOnceCommandHandler : ICommandResultNotificationHandler
    {
        private bool _fail = true;
        public Guid? CommandId { get; private set; }
        public ValueTask HandleAsync(DeviceCommand command, CancellationToken cancellationToken = default)
        {
            if (_fail) { _fail = false; throw new IOException("injected command notification failure"); }
            CommandId = command.Id;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TelemetryStore : ITelemetryObservationStore
    {
        public TelemetryObservation? Item { get; private set; }
        public ValueTask EnqueueAsync(TelemetryObservation observation, CancellationToken cancellationToken = default)
        {
            Item ??= observation;
            return ValueTask.CompletedTask;
        }
        public ValueTask<IReadOnlyList<TelemetryObservation>> ClaimDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<TelemetryObservation>>(
                Item is { Status: TelemetryObservationStatus.Pending } value && value.NextAttemptAt <= now ? [value] : []);
        public ValueTask<bool> TryUpdateAsync(TelemetryObservation observation, long expectedRevision, CancellationToken cancellationToken = default)
        {
            if (Item?.Revision != expectedRevision) return ValueTask.FromResult(false);
            Item = observation;
            return ValueTask.FromResult(true);
        }
        public ValueTask<int> DeleteProcessedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    }

    private sealed class CommandStore : ICommandObservationStore
    {
        public CommandObservation? Item { get; private set; }
        public ValueTask EnqueueAsync(CommandObservation observation, CancellationToken cancellationToken = default)
        {
            Item ??= observation;
            return ValueTask.CompletedTask;
        }
        public ValueTask<IReadOnlyList<CommandObservation>> ClaimDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<CommandObservation>>(
                Item is { Status: CommandObservationStatus.Pending } value && value.NextAttemptAt <= now ? [value] : []);
        public ValueTask<bool> TryUpdateAsync(CommandObservation observation, long expectedRevision, CancellationToken cancellationToken = default)
        {
            if (Item?.Revision != expectedRevision) return ValueTask.FromResult(false);
            Item = observation;
            return ValueTask.FromResult(true);
        }
        public ValueTask<int> DeleteProcessedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default) => ValueTask.FromResult(0);
    }
}
