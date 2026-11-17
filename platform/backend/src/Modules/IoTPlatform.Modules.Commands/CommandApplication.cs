using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Products;

namespace IoTPlatform.Modules.Commands;

public interface ICommandStore
{
    ValueTask<DeviceCommand?> FindAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default);
    ValueTask<DeviceCommand?> FindByIdempotencyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default);
    ValueTask AddAsync(DeviceCommand command, CancellationToken cancellationToken = default);
    ValueTask<bool> TryUpdateAsync(DeviceCommand command, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceCommand>> ListDispatchableAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceCommand>> ListDispatchableForDevicesAsync(DateTimeOffset now, int limit, IReadOnlySet<Guid> deviceIds, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("This command store does not implement scoped dispatch.");
    ValueTask<IReadOnlyList<DeviceCommand>> ListAwaitingDeadlineAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceCommand>> ListByIdsAsync(Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceCommand>> ListAsync(
        Guid tenantId,
        Guid? deviceId,
        DeviceCommandStatus? status,
        int limit,
        CancellationToken cancellationToken = default);
}

public interface IBatchCommandStore
{
    ValueTask AddAsync(BatchCommandTask task, CancellationToken cancellationToken = default);
    ValueTask<BatchCommandTask?> FindAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken = default);
    ValueTask<BatchCommandTask?> FindByIdempotencyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default);
    ValueTask UpdateAsync(BatchCommandTask task, CancellationToken cancellationToken = default);
    ValueTask<BatchCommandTask?> FindContainingCommandAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<BatchCommandTask>> ListAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default);
}

public interface ICommandTransport
{
    ValueTask<CommandTransportResult> DispatchAsync(DeviceCommand command, CancellationToken cancellationToken = default);
}

public sealed record SubmitCommand(
    Guid TenantId,
    Guid DeviceId,
    Guid ProfileId,
    FunctionDefinition Definition,
    JsonElement Parameters,
    string IdempotencyKey,
    string CorrelationId,
    DateTimeOffset? Deadline)
{
    public bool SystemOperation { get; init; }
}

public sealed class CommandService(
    ICommandStore commandStore,
    IBatchCommandStore batchStore,
    TimeProvider timeProvider,
    ICommandStateCommitter stateCommitter)
{
    public async ValueTask<(DeviceCommand Command, bool Created)> SubmitAsync(SubmitCommand request, CancellationToken cancellationToken = default)
    {
        EnsureOperationAccess(request);
        var existing = await commandStore.FindByIdempotencyAsync(request.TenantId, request.IdempotencyKey, cancellationToken);
        if (existing is not null) { EnsureSameSubmission(existing, request); return (existing, false); }
        var command = Prepare(request);
        try
        {
            await commandStore.AddAsync(command, cancellationToken);
            return (command, true);
        }
        catch (DomainRuleException exception) when (exception.ErrorCode == "command.idempotency_conflict")
        {
            var raced = await commandStore.FindByIdempotencyAsync(request.TenantId, request.IdempotencyKey, cancellationToken);
            if (raced is null) throw;
            EnsureSameSubmission(raced, request);
            return (raced, false);
        }
    }

    public async ValueTask<(BatchCommandTask Task, IReadOnlyList<DeviceCommand> Commands, bool Created)> SubmitBatchAsync(
        Guid tenantId,
        string commandType,
        int maxConcurrency,
        string idempotencyKey,
        IReadOnlyList<SubmitCommand> requests,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(maxConcurrency, requests.Count, requests.Select(request => request.DeviceId).ToArray());
        var key = idempotencyKey.Trim();
        if (key.Length is < 8 or > 200)
            throw new DomainRuleException("batch.idempotency_key_invalid", "Batch Idempotency-Key must contain 8 to 200 characters.");
        if (requests.Any(request => request.TenantId != tenantId || request.Definition.FunctionId != commandType))
            throw new DomainRuleException("batch.command_mismatch", "Every batch command must belong to the same tenant and command type.");

        var prepared = new List<(DeviceCommand Command, bool Exists)>(requests.Count);
        foreach (var request in requests)
        {
            EnsureOperationAccess(request);
            var existing = await commandStore.FindByIdempotencyAsync(tenantId, request.IdempotencyKey, cancellationToken);
            if (existing is not null) EnsureSameSubmission(existing, request);
            prepared.Add(existing is null ? (Prepare(request), false) : (existing, true));
        }

        var batch = await batchStore.FindByIdempotencyAsync(tenantId, key, cancellationToken);
        var created = batch is null;
        if (batch is null)
        {
            batch = new BatchCommandTask(
                DeterministicId(tenantId, $"batch:{key}"), tenantId, commandType, maxConcurrency,
                prepared.Select(item => item.Command.Id).ToArray(), timeProvider.GetUtcNow(), false, null, key);
            try { await batchStore.AddAsync(batch, cancellationToken); }
            catch (DomainRuleException exception) when (exception.ErrorCode == "batch.idempotency_conflict")
            {
                batch = await batchStore.FindByIdempotencyAsync(tenantId, key, cancellationToken);
                if (batch is null) throw;
                created = false;
            }
        }

        if (batch.CommandType != commandType || batch.MaxConcurrency != maxConcurrency
            || !batch.CommandIds.SequenceEqual(prepared.Select(item => item.Command.Id)))
            throw new DomainRuleException("batch.idempotency_mismatch", "Idempotency-Key was already used with a different batch request.");

        foreach (var item in prepared.Where(item => !item.Exists))
        {
            try { await commandStore.AddAsync(item.Command, cancellationToken); }
            catch (DomainRuleException exception) when (exception.ErrorCode == "command.idempotency_conflict") { }
        }
        var commands = await commandStore.ListByIdsAsync(tenantId, batch.CommandIds, cancellationToken);
        if (commands.Count != batch.CommandIds.Count)
            throw new DomainRuleException("batch.commands_incomplete", "Batch commands could not be persisted completely; retry with the same Idempotency-Key.");
        return (batch, commands, created);
    }

    public async ValueTask<DeviceCommand> GetRequiredAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default) =>
        await commandStore.FindAsync(tenantId, commandId, cancellationToken)
        ?? throw new DomainRuleException("command.not_found", "Command was not found.");

    public ValueTask<IReadOnlyList<DeviceCommand>> ListAsync(
        Guid tenantId,
        Guid? deviceId,
        DeviceCommandStatus? status,
        int limit,
        CancellationToken cancellationToken = default) =>
        commandStore.ListAsync(tenantId, deviceId, status, Math.Clamp(limit, 1, 1_000), cancellationToken);

    public ValueTask<IReadOnlyList<BatchCommandTask>> ListBatchesAsync(
        Guid tenantId,
        int limit,
        CancellationToken cancellationToken = default) =>
        batchStore.ListAsync(tenantId, Math.Clamp(limit, 1, 500), cancellationToken);

    public async ValueTask<DeviceCommand> CancelAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default)
    {
        var command = await GetRequiredAsync(tenantId, commandId, cancellationToken);
        var updated = command.Cancel(timeProvider.GetUtcNow());
        if (updated == command) return command;
        if (!await stateCommitter.TryCommitAsync(updated, command.Revision, cancellationToken))
            throw new DomainRuleException("command.revision_conflict", "Command was modified concurrently.");
        return updated;
    }

    public async ValueTask<BatchCommandTask> CreateBatchAsync(
        Guid tenantId,
        string commandType,
        int maxConcurrency,
        IReadOnlyList<Guid> commandIds,
        CancellationToken cancellationToken = default)
    {
        ValidateBatch(maxConcurrency, commandIds.Count, commandIds);
        var task = new BatchCommandTask(Guid.NewGuid(), tenantId, commandType, maxConcurrency, commandIds, timeProvider.GetUtcNow(), false, null, $"legacy:{Guid.NewGuid():N}");
        await batchStore.AddAsync(task, cancellationToken);
        return task;
    }

    public static Guid SubmissionId(Guid tenantId, string idempotencyKey) => DeterministicId(tenantId, $"command:{idempotencyKey.Trim()}");

    private static void EnsureOperationAccess(SubmitCommand request)
    {
        if (request.Definition.FunctionId.StartsWith("platform.", StringComparison.Ordinal) && !request.SystemOperation)
            throw new DomainRuleException("command.system_function", "平台内置功能须通过对应的参数应用或运维流程执行。");
    }

    private static void EnsureSameSubmission(DeviceCommand existing, SubmitCommand request)
    {
        if (existing.DeviceId != request.DeviceId || existing.ProfileId != request.ProfileId
            || existing.CommandType != request.Definition.FunctionId || !JsonElement.DeepEquals(existing.Parameters, request.Parameters))
            throw new DomainRuleException("command.idempotency_mismatch", "此请求标识已用于其他设备、功能或参数，请为新操作使用新的请求标识。");
    }

    private DeviceCommand Prepare(SubmitCommand request)
    {
        ProfileSchemaValidator.EnsureValidInstance(request.Definition.InputSchema, request.Parameters.GetRawText(), "command.parameters_invalid");
        return DeviceCommand.Create(
            SubmissionId(request.TenantId, request.IdempotencyKey),
            request.TenantId, request.DeviceId, request.ProfileId, request.Definition,
            request.Parameters, request.IdempotencyKey, request.CorrelationId, timeProvider.GetUtcNow(), request.Deadline);
    }

    private static void ValidateBatch(int maxConcurrency, int count, IReadOnlyCollection<Guid> ids)
    {
        if (count is < 1 or > 10_000 || ids.Distinct().Count() != count)
            throw new DomainRuleException("batch.targets_invalid", "Batch must contain 1 to 10,000 unique command targets.");
        if (maxConcurrency is < 1 or > 128)
            throw new DomainRuleException("batch.concurrency_invalid", "Batch concurrency must be between 1 and 128.");
    }

    private static Guid DeterministicId(Guid tenantId, string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}:{value}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    public async ValueTask<(BatchCommandTask Task, IReadOnlyList<DeviceCommand> Commands)> GetBatchAsync(
        Guid tenantId,
        Guid taskId,
        CancellationToken cancellationToken = default)
    {
        var task = await batchStore.FindAsync(tenantId, taskId, cancellationToken)
            ?? throw new DomainRuleException("batch.not_found", "Batch task was not found.");
        return (task, await commandStore.ListByIdsAsync(tenantId, task.CommandIds, cancellationToken));
    }

    public async ValueTask<BatchCommandTask> CancelBatchAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken = default)
    {
        var (task, commands) = await GetBatchAsync(tenantId, taskId, cancellationToken);
        foreach (var command in commands.Where(command => !command.IsTerminal))
        {
            try { await CancelAsync(tenantId, command.Id, cancellationToken); }
            catch (DomainRuleException exception) when (exception.ErrorCode == "command.cancel_too_late") { }
        }
        var updated = task with { CancellationRequested = true };
        await batchStore.UpdateAsync(updated, cancellationToken);
        return updated;
    }
}

public interface ICommandDispatchGuard
{
    ValueTask<IReadOnlySet<Guid>> EligibleDevicesAsync(CancellationToken cancellationToken);
    ValueTask<bool> CanDispatchAsync(DeviceCommand command, CancellationToken cancellationToken);
}

public sealed class CommandDispatcher(
    ICommandStore store,
    IBatchCommandStore batchStore,
    ICommandTransport transport,
    TimeProvider timeProvider,
    ICommandStateCommitter stateCommitter, ICommandDispatchGuard? guard = null)
{
    public async ValueTask<int> DispatchAvailableAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        await ExpireAwaitingRepliesAsync(now, Math.Clamp(limit, 1, 1_000), cancellationToken);
        var candidates = await store.ListDispatchableAsync(now, Math.Clamp(limit, 1, 1_000), cancellationToken);
        var commands = new List<DeviceCommand>(candidates.Count);
        var batches = new Dictionary<Guid, (BatchCommandTask Task, List<DeviceCommand> Commands)>();
        foreach (var command in candidates)
        {
            var batch = await batchStore.FindContainingCommandAsync(command.TenantId, command.Id, cancellationToken);
            if (batch is null) { commands.Add(command); continue; }
            if (batch.CancellationRequested) continue;
            if (!batches.TryGetValue(batch.Id, out var group))
            {
                group = (batch, []);
                batches.Add(batch.Id, group);
            }
            group.Commands.Add(command);
        }
        foreach (var group in batches.Values)
            commands.AddRange(group.Commands.Take(group.Task.MaxConcurrency));
        var dispatched = 0;
        await Parallel.ForEachAsync(commands, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken }, async (command, token) =>
        {
            if (guard is not null && !await guard.CanDispatchAsync(command, token)) return;
            var dispatching = command.BeginDispatch(timeProvider.GetUtcNow());
            if (!await store.TryUpdateAsync(dispatching, command.Revision, token)) return;
            DeviceCommand completed;
            if (dispatching.IsTerminal)
            {
                completed = dispatching;
            }
            else
            {
                try
                {
                    var result = await transport.DispatchAsync(dispatching, token);
                    completed = dispatching.ApplyResult(result, timeProvider.GetUtcNow());
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
                {
                    completed = dispatching.Fail(exception, timeProvider.GetUtcNow());
                }
            }
            if (!await stateCommitter.TryCommitAsync(completed, dispatching.Revision, token)) return;
            Interlocked.Increment(ref dispatched);
        });
        return dispatched;
    }

    public async ValueTask ExpireAwaitingRepliesAsync(
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken)
    {
        var candidates = await store.ListAwaitingDeadlineAsync(now, limit, cancellationToken);
        foreach (var command in candidates)
        {
            var timedOut = command.Timeout(now);
            if (timedOut != command)
                await stateCommitter.TryCommitAsync(timedOut, command.Revision, cancellationToken);
        }
    }
}
