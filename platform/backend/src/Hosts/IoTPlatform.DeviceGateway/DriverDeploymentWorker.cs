using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.DriverRuntime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

internal sealed class DriverDeploymentWorker(ManagedDriverRegistry registry, IServiceScopeFactory scopes, IHostApplicationLifetime lifetime,
    IConfiguration configuration, TimeProvider time, ILogger<DriverDeploymentWorker> logger) : BackgroundService
{
    private readonly string _gateway = GatewayIdentity.Resolve(configuration);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope(); var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
                foreach (var (id, failed) in registry.BootFailures.ToArray())
                {
                    var job = await store.FindAsync(failed.TenantId, "driver-deployment", id, stoppingToken);
                    if (job is null) continue;
                    var data = job.Read<DriverDeployment>() with { Detail = failed.Detail, ActualVersion = failed.ActualVersion };
                    if (await store.TrySaveAsync(job with { State = failed.ActualVersion is null ? "Failed" : "RolledBack", DueAt = null, Data = DocumentData.Write(data), Revision = job.Revision + 1, UpdatedAt = time.GetUtcNow() }, job.Revision, stoppingToken)) registry.AcknowledgeBootFailure(id);
                }
                foreach (var loaded in registry.Loaded.Values)
                {
                    var reconciled = await store.FindAsync(loaded.TenantId, "driver-deployment", loaded.DeploymentId, stoppingToken);
                    if (reconciled is null || reconciled.State is "Healthy" or "RolledBack" or "Cancelled") continue;
                    var data = reconciled.Read<DriverDeployment>() with { ActualVersion = loaded.Manifest.Version, PreviousPackageId = loaded.Previous?.PackageId, Detail = "网关启动后已加载并校验实际驱动版本。" };
                    await store.TrySaveAsync(reconciled with { State = "Healthy", DueAt = null, Data = DocumentData.Write(data), Revision = reconciled.Revision + 1, UpdatedAt = time.GetUtcNow() }, reconciled.Revision, stoppingToken);
                }
                var page = await store.QueryAsync(null, "driver-deployment", new(1, 100, DueBefore: time.GetUtcNow(), ParentId: DocumentData.StableId("gateway:" + _gateway)), stoppingToken);
                foreach (var row in page.Items)
                {
                    var data = row.Read<DriverDeployment>();
                    if (!registry.TenantIds.Contains(row.TenantId)) continue;
                    if (registry.Loaded.GetValueOrDefault(data.DriverId) is { } loaded && loaded.DeploymentId == row.Id)
                    {
                        data = data with { ActualVersion = loaded.Manifest.Version, PreviousPackageId = loaded.Previous?.PackageId, Detail = "网关已重启，并加载已验证签名的实际驱动版本。" };
                        await store.TrySaveAsync(row with { State = "Healthy", DueAt = null, Data = DocumentData.Write(data), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() }, row.Revision, stoppingToken); continue;
                    }
                    if (time.GetUtcNow() >= data.Deadline)
                    {
                        await store.TrySaveAsync(row with { State = "Failed", DueAt = null, Data = DocumentData.Write(data with { Detail = "部署超时，请检查网关日志及进程重启策略。" }), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() }, row.Revision, stoppingToken); continue;
                    }
                    if (row.State == "PendingRestart") continue;
                    var lease = row with { State = "Installing", DueAt = time.GetUtcNow().AddMinutes(1), Revision = row.Revision + 1, UpdatedAt = time.GetUtcNow() };
                    if (!await store.TrySaveAsync(lease, row.Revision, stoppingToken)) continue;
                    try
                    {
                        var package = await store.FindAsync(row.TenantId, "driver-package", data.PackageId, stoppingToken) ?? throw new InvalidDataException("Driver package missing.");
                        var record = package.Read<DriverPackageRecord>(); using var bytes = new MemoryStream();
                        for (var index = 0; index < record.ChunkCount; index++)
                        {
                            var chunk = await store.FindAsync(row.TenantId, "driver-artifact-chunk", DocumentData.StableId($"driver-chunk:{data.PackageId}:{index}"), stoppingToken) ?? throw new InvalidDataException("Driver artifact incomplete.");
                            var buffer = Convert.FromBase64String(chunk.Data.GetProperty("base64").GetString()!); bytes.Write(buffer);
                            if (bytes.Length > SignedDriverPackage.MaximumCompressedBytes) throw new InvalidDataException("Driver artifact too large.");
                        }
                        var installed = registry.Install(row.TenantId, data.PackageId, row.Id, record.Manifest, bytes.ToArray());
                        var pending = lease with { State = "PendingRestart", DueAt = time.GetUtcNow().AddSeconds(5), Data = DocumentData.Write(data with { PreviousPackageId = installed.Previous?.PackageId, Detail = "签名与文件校验通过，已原子切换版本；等待网关重启确认。" }), Revision = lease.Revision + 1, UpdatedAt = time.GetUtcNow() };
                        if (await store.TrySaveAsync(pending, lease.Revision, stoppingToken)) { lifetime.StopApplication(); return; }
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception error)
                    {
                        await store.TrySaveAsync(lease with { State = "Failed", DueAt = null, Data = DocumentData.Write(data with { Detail = "驱动安装失败（" + error.GetType().Name + "），原版本已保留。" }), Revision = lease.Revision + 1, UpdatedAt = time.GetUtcNow() }, lease.Revision, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError("Driver deployment reconciliation failed ({ErrorType}).", error.GetType().Name); }
            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }
    }
}
