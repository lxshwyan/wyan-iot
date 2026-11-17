using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryCommandStore : ICommandStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, DeviceCommand> _commands = [];

    public ValueTask<DeviceCommand?> FindAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var command = _commands.GetValueOrDefault(commandId);
            return ValueTask.FromResult(command?.TenantId == tenantId ? command : null);
        }
    }

    public ValueTask<DeviceCommand?> FindByIdempotencyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult(_commands.Values.FirstOrDefault(command =>
                command.TenantId == tenantId && command.IdempotencyKey == idempotencyKey));
        }
    }

    public ValueTask AddAsync(DeviceCommand command, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_commands.Values.Any(existing => existing.TenantId == command.TenantId && existing.IdempotencyKey == command.IdempotencyKey))
                throw new DomainRuleException("command.idempotency_conflict", "Idempotency-Key already exists.");
            _commands.Add(command.Id, command);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<bool> TryUpdateAsync(DeviceCommand command, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_commands.TryGetValue(command.Id, out var current) || current.Revision != expectedRevision)
                return ValueTask.FromResult(false);
            _commands[command.Id] = command;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<IReadOnlyList<DeviceCommand>> ListDispatchableAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceCommand>>(_commands.Values
                .Where(command => command.Status == DeviceCommandStatus.Accepted)
                .OrderBy(command => command.Deadline < now ? 0 : 1)
                .ThenBy(command => command.CreatedAt)
                .Take(limit)
                .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<DeviceCommand>> ListDispatchableForDevicesAsync(DateTimeOffset now, int limit, IReadOnlySet<Guid> deviceIds, CancellationToken cancellationToken = default)
    {
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<DeviceCommand>>(_commands.Values
            .Where(command => command.Status == DeviceCommandStatus.Accepted && deviceIds.Contains(command.DeviceId))
            .OrderBy(command => command.Deadline < now ? 0 : 1).ThenBy(command => command.CreatedAt).Take(limit).ToArray());
    }

    public ValueTask<IReadOnlyList<DeviceCommand>> ListAwaitingDeadlineAsync(
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceCommand>>(_commands.Values
                .Where(command => command.Status is DeviceCommandStatus.Accepted or DeviceCommandStatus.Dispatching
                    or DeviceCommandStatus.Sent
                    or DeviceCommandStatus.DeviceAcknowledged
                    or DeviceCommandStatus.Verifying)
                .Where(command => command.Deadline <= now)
                .OrderBy(command => command.Deadline)
                .Take(limit)
                .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<DeviceCommand>> ListByIdsAsync(Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var order = ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceCommand>>(_commands.Values
                .Where(command => command.TenantId == tenantId && order.ContainsKey(command.Id))
                .OrderBy(command => order[command.Id])
                .ToArray());
        }
    }

    public ValueTask<IReadOnlyList<DeviceCommand>> ListAsync(
        Guid tenantId,
        Guid? deviceId,
        DeviceCommandStatus? status,
        int limit,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<DeviceCommand>>(_commands.Values
                .Where(command => command.TenantId == tenantId)
                .Where(command => deviceId is null || command.DeviceId == deviceId)
                .Where(command => status is null || command.Status == status)
                .OrderByDescending(command => command.CreatedAt)
                .Take(limit)
                .ToArray());
        }
    }
}

public sealed class InMemoryBatchCommandStore : IBatchCommandStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, BatchCommandTask> _tasks = [];

    public ValueTask AddAsync(BatchCommandTask task, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_tasks.Values.Any(existing => existing.TenantId == task.TenantId && existing.IdempotencyKey == task.IdempotencyKey))
                throw new DomainRuleException("batch.idempotency_conflict", "Batch Idempotency-Key already exists.");
            _tasks.Add(task.Id, task);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<BatchCommandTask?> FindAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var task = _tasks.GetValueOrDefault(taskId);
            return ValueTask.FromResult(task?.TenantId == tenantId ? task : null);
        }
    }

    public ValueTask UpdateAsync(BatchCommandTask task, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _tasks[task.Id] = task;
        return ValueTask.CompletedTask;
    }

    public ValueTask<BatchCommandTask?> FindByIdempotencyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_tasks.Values.FirstOrDefault(task => task.TenantId == tenantId && task.IdempotencyKey == idempotencyKey));
    }

    public ValueTask<BatchCommandTask?> FindContainingCommandAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_tasks.Values.FirstOrDefault(task => task.TenantId == tenantId && task.CommandIds.Contains(commandId)));
    }

    public ValueTask<IReadOnlyList<BatchCommandTask>> ListAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            return ValueTask.FromResult<IReadOnlyList<BatchCommandTask>>(_tasks.Values
                .Where(task => task.TenantId == tenantId)
                .OrderByDescending(task => task.CreatedAt)
                .Take(limit)
                .ToArray());
        }
    }
}
