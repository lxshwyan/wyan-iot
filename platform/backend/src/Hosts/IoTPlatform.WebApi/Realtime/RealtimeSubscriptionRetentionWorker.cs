using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.WebApi;

internal sealed class RealtimeSubscriptionRetentionWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<RealtimeSubscriptionRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
                var rows = await store.QueryAsync(null, PlatformHub.SubscriptionKind, new(PageSize: 1000, DueBefore: clock.GetUtcNow()), stoppingToken);
                foreach (var row in rows.Items) await store.TryDeleteAsync(row.TenantId, row.Kind, row.Id, row.Revision, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("Expired realtime subscription cleanup deferred ({ErrorType}).", error.GetType().Name); }
        }
    }
}
