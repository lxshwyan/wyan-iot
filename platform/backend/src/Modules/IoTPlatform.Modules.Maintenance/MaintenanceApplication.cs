using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Modules.Maintenance;

public interface IMaintenanceStore
{
    ValueTask AddFirmwareAsync(FirmwarePackage package, CancellationToken cancellationToken = default);
    ValueTask<FirmwarePackage?> FindFirmwareAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<FirmwarePackage>> ListFirmwareAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask AddTaskAsync(MaintenanceTask task, CancellationToken cancellationToken = default);
    ValueTask<MaintenanceTask?> FindTaskAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<MaintenanceTask>> ListTasksAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask UpdateTaskAsync(MaintenanceTask task, long expectedRevision, CancellationToken cancellationToken = default);
}

public sealed class MaintenanceService(
    IMaintenanceStore store,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    public async ValueTask<FirmwarePackage> CreateFirmwareAsync(
        Guid tenantId, Guid productProfileId, string name, string version, Uri downloadUri,
        string sha256, long sizeBytes, CancellationToken cancellationToken = default)
    {
        var package = FirmwarePackage.Create(idGenerator.NewGuid(), tenantId, productProfileId, name, version, downloadUri, sha256, sizeBytes, timeProvider.GetUtcNow());
        await store.AddFirmwareAsync(package, cancellationToken);
        return package;
    }

    public ValueTask<IReadOnlyList<FirmwarePackage>> ListFirmwareAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        store.ListFirmwareAsync(tenantId, cancellationToken);

    public async ValueTask<FirmwarePackage> GetRequiredFirmwareAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        await store.FindFirmwareAsync(tenantId, id, cancellationToken)
        ?? throw new ResourceNotFoundException("maintenance.firmware_not_found", "固件包不存在。");

    public async ValueTask<MaintenanceTask> CreateTaskAsync(
        Guid tenantId, MaintenanceTaskKind kind, string name, Guid? firmwarePackageId,
        IReadOnlyList<Guid> deviceIds, string commandType, System.Text.Json.JsonElement parameters,
        int maxConcurrency, CancellationToken cancellationToken = default)
    {
        if (firmwarePackageId is { } packageId) await GetRequiredFirmwareAsync(tenantId, packageId, cancellationToken);
        var task = MaintenanceTask.Create(idGenerator.NewGuid(), tenantId, kind, name, firmwarePackageId, deviceIds, commandType, parameters, maxConcurrency, timeProvider.GetUtcNow());
        await store.AddTaskAsync(task, cancellationToken);
        return task;
    }

    public ValueTask<IReadOnlyList<MaintenanceTask>> ListTasksAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        store.ListTasksAsync(tenantId, cancellationToken);

    public async ValueTask<MaintenanceTask> GetRequiredTaskAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        await store.FindTaskAsync(tenantId, id, cancellationToken)
        ?? throw new ResourceNotFoundException("maintenance.task_not_found", "运维任务不存在。");

    public async ValueTask<MaintenanceTask> AttachBatchAsync(Guid tenantId, Guid id, Guid batchId, CancellationToken cancellationToken = default)
    {
        var task = await GetRequiredTaskAsync(tenantId, id, cancellationToken);
        var updated = task.Submit(batchId, timeProvider.GetUtcNow());
        await store.UpdateTaskAsync(updated, task.Revision, cancellationToken);
        return updated;
    }

    public async ValueTask<MaintenanceTask> RequestCancellationAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        var task = await GetRequiredTaskAsync(tenantId, id, cancellationToken);
        var updated = task.RequestCancellation();
        if (updated.Revision != task.Revision) await store.UpdateTaskAsync(updated, task.Revision, cancellationToken);
        return updated;
    }
}
