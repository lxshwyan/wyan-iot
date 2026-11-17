namespace IoTPlatform.WebApi;

internal abstract class OperationalWorkflowWorker(IServiceScopeFactory scopes, ILogger logger) : BackgroundService
{
    protected abstract ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await ProcessAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError("Operational workflow cycle failed ({ErrorType}); durable work remains queued.", error.GetType().Name); }
            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }
    }
}

internal sealed class SceneTriggerWorker(IServiceScopeFactory scopes, ILogger<SceneTriggerWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct) => services.GetRequiredService<SceneService>().ProcessScenesAsync(ct);
}
internal sealed class SceneExecutionWorker(IServiceScopeFactory scopes, ILogger<SceneExecutionWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct) => services.GetRequiredService<SceneService>().ProcessExecutionsAsync(ct);
}
internal sealed class NotificationDeliveryWorker(IServiceScopeFactory scopes, ILogger<NotificationDeliveryWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct) => services.GetRequiredService<NotificationService>().ProcessDueAsync(ct);
}

internal sealed class DeviceImportWorker(IServiceScopeFactory scopes, ILogger<DeviceImportWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct) => services.GetRequiredService<DeviceImportService>().ProcessDueAsync(ct);
}

internal sealed class CommandDeadlineWorker(IServiceScopeFactory scopes, ILogger<CommandDeadlineWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct) => services.GetRequiredService<IoTPlatform.Modules.Commands.CommandDispatcher>()
        .ExpireAwaitingRepliesAsync(services.GetRequiredService<TimeProvider>().GetUtcNow(), 1000, ct);
}

internal sealed class MaintenanceRolloutWorker(IServiceScopeFactory scopes, ILogger<MaintenanceRolloutWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct) => services.GetRequiredService<MaintenanceRolloutService>().ProcessDueAsync(ct);
}

internal sealed class DriverDeploymentDeadlineWorker(IServiceScopeFactory scopes, ILogger<DriverDeploymentDeadlineWorker> logger)
    : OperationalWorkflowWorker(scopes, logger)
{
    protected override async ValueTask ProcessAsync(IServiceProvider services, CancellationToken ct)
    {
        var store = services.GetRequiredService<IoTPlatform.BuildingBlocks.Application.IPlatformDocumentStore>(); var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        foreach (var row in (await store.QueryAsync(null, DriverPackageEndpoints.Deployments, new(1, 100, DueBefore: now), ct)).Items)
        {
            var data = IoTPlatform.BuildingBlocks.Application.DocumentData.Read<IoTPlatform.Modules.DriverRuntime.DriverDeployment>(row);
            if (data.Deadline > now) continue;
            var unknown = row.State is "Installing" or "PendingRestart";
            data = data with { Detail = unknown ? "安装或重启结果暂时无法确认，请检查网关；恢复连接后会核对实际版本。" : "网关未在时限内接收任务，未确认安装。" };
            await store.TrySaveAsync(row with { State = unknown ? "Unknown" : "Failed", DueAt = null, Data = IoTPlatform.BuildingBlocks.Application.DocumentData.Write(data), Revision = row.Revision + 1, UpdatedAt = now }, row.Revision, ct);
        }
    }
}
