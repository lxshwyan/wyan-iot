using System.Text.Json;
using IoTPlatform.Adapters.InMemory;
using IoTPlatform.Adapters.Simulator;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Products;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using Xunit;

namespace IoTPlatform.Modules.Tests;

public sealed class CommandTests
{
    [Fact]
    public async Task Command_is_idempotent_and_reaches_device_confirmed_success()
    {
        var store = new InMemoryCommandStore();
        var batchStore = new InMemoryBatchCommandStore();
        var committer = Committer(store);
        var service = new CommandService(store, batchStore, TimeProvider.System, committer);
        var transport = new SimulatorCommandTransport();
        var dispatcher = new CommandDispatcher(store, batchStore, transport, TimeProvider.System, committer);
        var request = CreateSubmit("door-command-0001", EmptyObject());

        var first = await service.SubmitAsync(request);
        var replay = await service.SubmitAsync(request);
        Assert.True(first.Created);
        Assert.False(replay.Created);
        Assert.Equal(first.Command.Id, replay.Command.Id);

        Assert.Equal(1, await dispatcher.DispatchAvailableAsync());
        var completed = await service.GetRequiredAsync(first.Command.TenantId, first.Command.Id);
        Assert.Equal(DeviceCommandStatus.Succeeded, completed.Status);
        Assert.Equal("open", completed.Output["reportedState"].GetString());
        Assert.NotNull(completed.CompletedAt);
    }

    [Fact]
    public async Task Retry_keys_are_bound_to_target_and_payload_and_system_operations_cannot_be_invoked_as_public_functions()
    {
        var store = new InMemoryCommandStore();
        var service = new CommandService(store, new InMemoryBatchCommandStore(), TimeProvider.System, Committer(store));
        var request = CreateSubmit("bound-command-0001", EmptyObject());
        await service.SubmitAsync(request);
        var targetMismatch = await Assert.ThrowsAsync<DomainRuleException>(async () => await service.SubmitAsync(request with { DeviceId = Guid.NewGuid() }));
        Assert.Equal("command.idempotency_mismatch", targetMismatch.ErrorCode);
        var payloadMismatch = await Assert.ThrowsAsync<DomainRuleException>(async () => await service.SubmitAsync(request with { Parameters = JsonSerializer.SerializeToElement(new { value = 1 }) }));
        Assert.Equal("command.idempotency_mismatch", payloadMismatch.ErrorCode);
        var system = request with { Definition = request.Definition with { FunctionId = "platform.property.write" }, IdempotencyKey = "system-command-0001" };
        var denied = await Assert.ThrowsAsync<DomainRuleException>(async () => await service.SubmitAsync(system));
        Assert.Equal("command.system_function", denied.ErrorCode);
        Assert.True((await service.SubmitAsync(system with { SystemOperation = true })).Created);
    }

    [Fact]
    public async Task Batch_preserves_each_device_result_and_supports_cancellation()
    {
        var store = new InMemoryCommandStore();
        var batches = new InMemoryBatchCommandStore();
        var committer = Committer(store);
        var service = new CommandService(store, batches, TimeProvider.System, committer);
        var accepted = await service.SubmitAsync(CreateSubmit("batch-command-0001", EmptyObject()));
        var rejected = await service.SubmitAsync(CreateSubmit("batch-command-0002", JsonSerializer.SerializeToElement(new { simulate = "reject" })) with { DeviceId = Guid.NewGuid() });
        var task = await service.CreateBatchAsync(accepted.Command.TenantId, "door.open", 2, [accepted.Command.Id, rejected.Command.Id]);

        var dispatcher = new CommandDispatcher(store, batches, new SimulatorCommandTransport(), TimeProvider.System, committer);
        Assert.Equal(2, await dispatcher.DispatchAvailableAsync());
        var (_, results) = await service.GetBatchAsync(task.TenantId, task.Id);
        Assert.Contains(results, command => command.Status == DeviceCommandStatus.Succeeded);
        Assert.Contains(results, command => command.Status == DeviceCommandStatus.Rejected);

        var pending = await service.SubmitAsync(CreateSubmit("batch-command-0003", EmptyObject()) with { DeviceId = Guid.NewGuid() });
        var cancelTask = await service.CreateBatchAsync(pending.Command.TenantId, "door.open", 1, [pending.Command.Id]);
        await service.CancelBatchAsync(cancelTask.TenantId, cancelTask.Id);
        var cancelled = await service.GetRequiredAsync(pending.Command.TenantId, pending.Command.Id);
        Assert.Equal(DeviceCommandStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public async Task Batch_dispatcher_honors_declared_concurrency_per_cycle()
    {
        var store = new InMemoryCommandStore();
        var batches = new InMemoryBatchCommandStore();
        var committer = Committer(store);
        var service = new CommandService(store, batches, TimeProvider.System, committer);
        var submitted = new List<DeviceCommand>();
        for (var index = 0; index < 3; index++)
            submitted.Add((await service.SubmitAsync(CreateSubmit($"limited-command-{index:D4}", EmptyObject()))).Command);
        await service.CreateBatchAsync(submitted[0].TenantId, "door.open", 1, submitted.Select(item => item.Id).ToArray());
        var dispatcher = new CommandDispatcher(store, batches, new SimulatorCommandTransport(), TimeProvider.System, committer);

        Assert.Equal(1, await dispatcher.DispatchAvailableAsync());
        Assert.Equal(1, await dispatcher.DispatchAvailableAsync());
        Assert.Equal(1, await dispatcher.DispatchAvailableAsync());
        foreach (var command in submitted)
            Assert.Equal(DeviceCommandStatus.Succeeded, (await service.GetRequiredAsync(command.TenantId, command.Id)).Status);
    }

    [Fact]
    public async Task Batch_is_created_before_commands_and_replay_returns_the_same_task()
    {
        var store = new InMemoryCommandStore();
        var batches = new InMemoryBatchCommandStore();
        var service = new CommandService(store, batches, TimeProvider.System, Committer(store));
        var first = CreateSubmit("reliable-batch-0001-a", EmptyObject());
        var second = CreateSubmit("reliable-batch-0001-b", EmptyObject()) with
        {
            TenantId = first.TenantId,
            DeviceId = Guid.NewGuid(),
        };

        var created = await service.SubmitBatchAsync(
            first.TenantId, "door.open", 1, "reliable-batch-root-0001", [first, second]);
        var replay = await service.SubmitBatchAsync(
            first.TenantId, "door.open", 1, "reliable-batch-root-0001", [first, second]);

        Assert.True(created.Created);
        Assert.False(replay.Created);
        Assert.Equal(created.Task.Id, replay.Task.Id);
        Assert.Equal(2, replay.Commands.Count);
        var mismatch = await Assert.ThrowsAsync<IoTPlatform.BuildingBlocks.Domain.DomainRuleException>(async () =>
            await service.SubmitBatchAsync(
                first.TenantId, "door.open", 2, "reliable-batch-root-0001", [first, second]));
        Assert.Equal("batch.idempotency_mismatch", mismatch.ErrorCode);
    }

    [Fact]
    public void Broker_publish_waits_for_a_correlated_device_result_before_success()
    {
        var now = DateTimeOffset.UtcNow;
        var command = DeviceCommand.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            FunctionDefinition.Create(
                "fan.set", "Set fan", "{}", CommandRiskLevel.Medium, "device", 5_000,
                OfflineCommandPolicy.Reject, true, true,
                CommandSuccessCriterion.DeviceAcknowledged),
            EmptyObject(), "mqtt-command-0001", "mqtt-command-0001", now, now.AddSeconds(4));
        var dispatching = command.BeginDispatch(now);
        var sent = dispatching.ApplyResult(new CommandTransportResult(
            Accepted: true,
            DeviceAcknowledged: false,
            StateConfirmed: false,
            Output: new Dictionary<string, JsonElement>(),
            Code: "mqtt.command_published",
            PendingDeviceReply: true), now);

        Assert.Equal(DeviceCommandStatus.Sent, sent.Status);
        Assert.Null(sent.CompletedAt);

        var completed = sent.ApplyDeviceReply(new CommandTransportResult(
            Accepted: true,
            DeviceAcknowledged: true,
            StateConfirmed: false,
            Output: new Dictionary<string, JsonElement>
            {
                ["acceptedBy"] = JsonSerializer.SerializeToElement("controller-1"),
            },
            Code: "device.accepted"), now.AddMilliseconds(80));

        Assert.Equal(DeviceCommandStatus.Succeeded, completed.Status);
        Assert.Equal("controller-1", completed.Output["acceptedBy"].GetString());
        Assert.NotNull(completed.CompletedAt);
    }

    [Fact]
    public void Command_awaiting_device_reply_times_out_at_its_deadline()
    {
        var now = DateTimeOffset.UtcNow;
        var command = DeviceCommand.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            FunctionDefinition.Create(
                "relay.set", "Set relay", "{}", CommandRiskLevel.Low, "device", 2_000,
                OfflineCommandPolicy.Reject, true, true,
                CommandSuccessCriterion.StateConfirmed),
            EmptyObject(), "mqtt-command-0002", "mqtt-command-0002", now, now.AddSeconds(1));
        var sent = command.BeginDispatch(now).ApplyResult(new CommandTransportResult(
            true, false, false, new Dictionary<string, JsonElement>(), PendingDeviceReply: true), now);

        Assert.Equal(DeviceCommandStatus.Sent, sent.Timeout(now.AddMilliseconds(999)).Status);
        Assert.Equal(DeviceCommandStatus.TimedOut, sent.Timeout(now.AddSeconds(1)).Status);
    }

    private static SubmitCommand CreateSubmit(string key, JsonElement parameters)
    {
        var tenantId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var definition = FunctionDefinition.Create(
            "door.open", "Open door", "{}", CommandRiskLevel.High, "device", 5_000,
            OfflineCommandPolicy.Reject, true, false, CommandSuccessCriterion.StateConfirmed, "door.state == open");
        return new SubmitCommand(
            tenantId, Guid.NewGuid(), Guid.NewGuid(), definition, parameters, key, key, DateTimeOffset.UtcNow.AddSeconds(4));
    }

    private static JsonElement EmptyObject() => JsonDocument.Parse("{}").RootElement.Clone();

    private static ICommandStateCommitter Committer(ICommandStore store) =>
        new ObservingCommandStateCommitter(store, new NullCommandResultObserver());
}
