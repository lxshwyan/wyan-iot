using IoTPlatform.BuildingBlocks.Observability;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Telemetry;
using IoTPlatform.Modules.Tenancy;
using IoTPlatform.Modules.Commands;

namespace IoTPlatform.WebApi;

internal sealed class TelemetryRetentionWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<TelemetryRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retentionDays = Math.Clamp(configuration.GetValue("Telemetry:RetentionDays", 90), 1, 3650);
        var observationRetentionDays = Math.Clamp(configuration.GetValue("Telemetry:ObservationRetentionDays", 7), 1, 365);
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var deduplication = scope.ServiceProvider.GetRequiredService<IMessageDeduplicationStore>();
                while (await deduplication.DeleteExpiredAsync(timeProvider.GetUtcNow(), 10_000, stoppingToken) == 10_000) { }

                var tenants = await scope.ServiceProvider.GetRequiredService<ITenantAccessStore>().ListAllTenantsAsync(stoppingToken);
                var timeSeries = scope.ServiceProvider.GetRequiredService<ITelemetryTimeSeriesStore>();
                var events = scope.ServiceProvider.GetRequiredService<IDeviceEventStore>();
                var cutoff = timeProvider.GetUtcNow().AddDays(-retentionDays);
                var documents = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
                while (true)
                {
                    var expiredPositions = await documents.QueryAsync(null, PositionHistoryService.Kind, new(1, 1000, DueBefore: cutoff), stoppingToken);
                    foreach (var row in expiredPositions.Items) await documents.TryDeleteAsync(row.TenantId, PositionHistoryService.Kind, row.Id, row.Revision, stoppingToken);
                    if (expiredPositions.Items.Count < 1000) break;
                }
                foreach (var tenant in tenants)
                {
                    while (await timeSeries.DeleteBeforeAsync(tenant.Id, cutoff, 10_000, stoppingToken) == 10_000) { }
                    while (await events.DeleteBeforeAsync(tenant.Id, cutoff, 10_000, stoppingToken) == 10_000) { }
                }

                var observations = scope.ServiceProvider.GetService<ITelemetryObservationStore>();
                if (observations is not null)
                {
                    var observationCutoff = timeProvider.GetUtcNow().AddDays(-observationRetentionDays);
                    while (await observations.DeleteProcessedBeforeAsync(observationCutoff, 10_000, stoppingToken) == 10_000) { }
                }
                var commandObservations = scope.ServiceProvider.GetService<ICommandObservationStore>();
                if (commandObservations is not null)
                {
                    var observationCutoff = timeProvider.GetUtcNow().AddDays(-observationRetentionDays);
                    while (await commandObservations.DeleteProcessedBeforeAsync(observationCutoff, 10_000, stoppingToken) == 10_000) { }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception exception)
            {
                PlatformObservability.RecordWorkerFailure("telemetry-retention");
                logger.LogError(exception, "Telemetry retention cycle failed.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
