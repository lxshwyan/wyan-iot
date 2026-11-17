using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.DriverRuntime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

internal sealed class EdgeBufferActionWorker(EdgeDataStore edge, IServiceScopeFactory scopes,
    IConfiguration configuration, TimeProvider clock, ILogger<EdgeBufferActionWorker> logger) : BackgroundService
{
    private readonly string _gatewayId = GatewayIdentity.Resolve(configuration);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var ct = timeout.Token;
                await using var scope = scopes.CreateAsyncScope();
                var documents = scope.ServiceProvider.GetRequiredService<IPlatformDocumentStore>();
                var rows = await documents.QueryAsync(null, "edge-buffer-action", new(PageSize: 100,
                    DueBefore: clock.GetUtcNow(), ParentId: DocumentData.StableId("gateway:" + _gatewayId)), ct);
                foreach (var row in rows.Items)
                {
                    var data = row.Read<EdgeBufferAction>();
                    if (data.GatewayId != _gatewayId) continue;
                    if (data.ExpiresAt <= clock.GetUtcNow())
                    {
                        await documents.TrySaveAsync(row with
                        {
                            State = "Expired",
                            DueAt = null,
                            Revision = row.Revision + 1,
                            UpdatedAt = clock.GetUtcNow(),
                            Data = DocumentData.Write(data with { Error = "edge.action_expired" })
                        }, row.Revision, ct);
                        continue;
                    }
                    var lease = row with { State = "Running", DueAt = clock.GetUtcNow().AddSeconds(5), Revision = row.Revision + 1, UpdatedAt = clock.GetUtcNow() };
                    if (!await documents.TrySaveAsync(lease, row.Revision, ct)) continue;
                    var affected = edge.ApplyAction(row.Id, row.TenantId, data.DeviceId, data.Action);
                    await documents.TrySaveAsync(lease with
                    {
                        State = "Succeeded",
                        DueAt = null,
                        Revision = lease.Revision + 1,
                        UpdatedAt = clock.GetUtcNow(),
                        Data = DocumentData.Write(data with { Affected = affected })
                    }, lease.Revision, ct);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning("Edge buffer actions are deferred ({ErrorType}).", error.GetType().Name); }
        }
    }
}
