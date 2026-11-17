using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Maintenance;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryMaintenanceStore : IMaintenanceStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, FirmwarePackage> _packages = [];
    private readonly Dictionary<Guid, MaintenanceTask> _tasks = [];
    public ValueTask AddFirmwareAsync(FirmwarePackage package, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock) _packages.Add(package.Id, package); return ValueTask.CompletedTask;
    }
    public ValueTask<FirmwarePackage?> FindFirmwareAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock) { var value = _packages.GetValueOrDefault(id); return ValueTask.FromResult(value?.TenantId == tenantId ? value : null); }
    }
    public ValueTask<IReadOnlyList<FirmwarePackage>> ListFirmwareAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock) return ValueTask.FromResult<IReadOnlyList<FirmwarePackage>>(_packages.Values.Where(value => value.TenantId == tenantId).OrderByDescending(value => value.CreatedAt).ToArray());
    }
    public ValueTask AddTaskAsync(MaintenanceTask task, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock) _tasks.Add(task.Id, task); return ValueTask.CompletedTask;
    }
    public ValueTask<MaintenanceTask?> FindTaskAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock) { var value = _tasks.GetValueOrDefault(id); return ValueTask.FromResult(value?.TenantId == tenantId ? value : null); }
    }
    public ValueTask<IReadOnlyList<MaintenanceTask>> ListTasksAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock) return ValueTask.FromResult<IReadOnlyList<MaintenanceTask>>(_tasks.Values.Where(value => value.TenantId == tenantId).OrderByDescending(value => value.CreatedAt).ToArray());
    }
    public ValueTask UpdateTaskAsync(MaintenanceTask task, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); lock (_lock)
        {
            if (!_tasks.TryGetValue(task.Id, out var current) || current.TenantId != task.TenantId) throw new DomainRuleException("maintenance.task_not_found", "运维任务不存在。");
            if (current.Revision != expectedRevision) throw new DomainRuleException("maintenance.task_revision_conflict", "运维任务已被其他操作修改。");
            _tasks[task.Id] = task;
        }
        return ValueTask.CompletedTask;
    }
}
