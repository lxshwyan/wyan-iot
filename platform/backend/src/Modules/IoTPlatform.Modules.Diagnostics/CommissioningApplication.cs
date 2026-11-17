using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Diagnostics;

public interface IDeviceCommissioningStore
{
    ValueTask AddAsync(DeviceCommissioningRun run, int tenantActiveLimit, CancellationToken cancellationToken = default);
    ValueTask<DeviceCommissioningRun?> FindAsync(Guid tenantId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<DeviceCommissioningRun>> ListAsync(Guid tenantId, int limit, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<DeviceCommissioningRun?> TryClaimNextAsync(string gatewayId, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<DeviceCommissioningRun> SaveAsync(DeviceCommissioningRun run, string gatewayId, CancellationToken cancellationToken = default);
    ValueTask<DeviceCommissioningRun> RequestCancellationAsync(Guid tenantId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken = default);
    ValueTask<int> ExpireAndPurgeAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
}

public sealed class DeviceCommissioningService(
    IDeviceCommissioningStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public const int TenantActiveRunLimit = 5;

    public async ValueTask<DeviceCommissioningRun> StartAsync(
        Guid tenantId,
        Guid deviceId,
        string createdBy,
        string assignedGatewayId,
        IReadOnlyList<string> pointIds,
        DeviceCommissioningCommand? command,
        int timeoutSeconds = 180,
        CancellationToken cancellationToken = default)
    {
        var run = DeviceCommissioningRun.Create(
            ids.NewGuid(), tenantId, deviceId, createdBy, assignedGatewayId,
            pointIds, command, timeoutSeconds, timeProvider.GetUtcNow());
        await store.AddAsync(run, TenantActiveRunLimit, cancellationToken);
        return run;
    }

    public async ValueTask<DeviceCommissioningRun> GetRequiredAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, runId, timeProvider.GetUtcNow(), cancellationToken)
        ?? throw new ResourceNotFoundException("commissioning.run_not_found", "现场调试记录不存在或已超过保留期。");

    public ValueTask<IReadOnlyList<DeviceCommissioningRun>> ListAsync(
        Guid tenantId,
        int limit = 100,
        CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, Math.Clamp(limit, 1, 200), timeProvider.GetUtcNow(), cancellationToken);

    public ValueTask<DeviceCommissioningRun> CancelAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken cancellationToken = default) =>
        store.RequestCancellationAsync(tenantId, runId, timeProvider.GetUtcNow(), cancellationToken);

    public ValueTask<int> ExpireAndPurgeAsync(CancellationToken cancellationToken = default) =>
        store.ExpireAndPurgeAsync(timeProvider.GetUtcNow(), cancellationToken);
}
