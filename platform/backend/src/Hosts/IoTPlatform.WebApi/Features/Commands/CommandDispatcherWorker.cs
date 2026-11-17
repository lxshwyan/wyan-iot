using IoTPlatform.Modules.Commands;
using IoTPlatform.BuildingBlocks.Observability;

namespace IoTPlatform.WebApi;

internal sealed class CommandDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<CommandDispatcherWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var count = await scope.ServiceProvider.GetRequiredService<CommandDispatcher>()
                    .DispatchAvailableAsync(cancellationToken: stoppingToken);
                PlatformObservability.RecordCommands(count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                PlatformObservability.RecordWorkerFailure("command");
                logger.LogError(exception, "Command dispatcher iteration failed.");
            }
        }
    }
}
