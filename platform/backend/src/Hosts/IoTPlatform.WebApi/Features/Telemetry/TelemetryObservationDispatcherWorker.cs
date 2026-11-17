using IoTPlatform.BuildingBlocks.Observability;
using IoTPlatform.Modules.Telemetry;

namespace IoTPlatform.WebApi;

internal sealed class TelemetryObservationDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<TelemetryObservationDispatcherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var dispatcher = scope.ServiceProvider.GetRequiredService<TelemetryObservationDispatcher>();
                await dispatcher.DispatchDueAsync(200, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                PlatformObservability.RecordWorkerFailure("telemetry-observation");
                logger.LogError(exception, "Telemetry observation dispatch cycle failed.");
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken);
        }
    }
}
