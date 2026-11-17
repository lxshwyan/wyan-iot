using IoTPlatform.BuildingBlocks.Observability;
using IoTPlatform.Modules.Commands;

namespace IoTPlatform.WebApi;

internal sealed class CommandObservationDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<CommandObservationDispatcherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CommandObservationDispatcher>()
                    .DispatchDueAsync(200, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                PlatformObservability.RecordWorkerFailure("command-observation");
                logger.LogError(exception, "Command observation dispatch cycle failed.");
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
        }
    }
}
