using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using IoTPlatform.Modules.Diagnostics;
using IoTPlatform.Modules.Products;
using IoTPlatform.Modules.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IoTPlatform.DeviceGateway;

public sealed class EdgeDeliveryWorker(EdgeDataStore store, IServiceScopeFactory scopes,
    TimeProvider clock, ILogger<EdgeDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await DeliverAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogError("Edge outbox cannot be read ({ErrorType}); committed data remains on disk.", error.GetType().Name); }
        }
    }

    public async ValueTask<int> DeliverAsync(CancellationToken cancellationToken = default)
    {
        var count = 0;
        foreach (var record in store.PendingDiagnostics())
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(1));
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider.GetService<DataPipelineDiagnostics>();
                if (service is null) break;
                var trace = await service.ResumeAsync(record, timeout.Token);
                await trace.SaveAsync(record.State, timeout.Token);
                store.ConfirmDiagnostic(record.Id);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) { logger.LogWarning("Local diagnostic upload is deferred ({ErrorType}).", error.GetType().Name); break; }
        }
        foreach (var pending in store.Pending(200))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var scope = scopes.CreateAsyncScope();
            DataPipelineCapture? capture = null;
            var state = "Buffered";
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var ct = timeout.Token;
                if (pending.Diagnostic is not null && scope.ServiceProvider.GetService<DataPipelineDiagnostics>() is { } diagnostics)
                {
                    capture = await diagnostics.ResumeAsync(pending.Diagnostic, ct);
                    capture.Start("Recovery");
                    capture.Complete(output: new { pending.Attempts, pending.CreatedAt, backlogSeconds = Math.Max(0, (clock.GetUtcNow() - pending.CreatedAt).TotalSeconds) });
                    capture.Start("Model");
                }
                var message = pending.Message;
                var device = await scope.ServiceProvider.GetRequiredService<IDeviceStore>().FindAsync(message.TenantId, message.DeviceId, ct);
                if (device is null || device.LifecycleStatus != DeviceLifecycleStatus.Active)
                    throw new DomainRuleException("edge.device_not_active", "补传设备已停用或不存在。");
                if (device.ProductProfileId != message.ProfileId)
                    throw new DomainRuleException("edge.profile_binding_changed", "设备已更换产品版本，旧消息已隔离。");
                var profile = await scope.ServiceProvider.GetRequiredService<IProductProfileStore>().FindAsync(message.TenantId, message.ProfileId, ct);
                if (profile is null || !profile.Published || profile.Version != message.ProfileVersion)
                    throw new DomainRuleException("edge.profile_unavailable", "补传所需产品版本不可用。");
                ProfilePayloadValidator.ValidateMessage(profile, message.Kind, message.EventType, message.Payload, message.PointMetadata);
                capture?.Complete(output: new { profile.Id, profile.Version });
                var historical = pending.Attempts > 0 || clock.GetUtcNow() - message.ReceivedAt > TimeSpan.FromSeconds(10);
                capture?.Start("Persist");
                var receipt = await scope.ServiceProvider.GetRequiredService<TelemetryIngestionService>()
                    .IngestAsync(message with { Backfill = historical }, ct);
                capture?.Complete(receipt.Duplicate ? "Duplicate" : receipt.Late ? "Late" : "Succeeded", output: new { receipt, backfill = historical });
                // Remove only after the shared store confirms ingestion; message identity survives an ambiguous ACK.
                store.Confirm(pending.Id); count++;
                state = receipt.Duplicate ? "Duplicate" : receipt.Late || historical ? "StoredLate" : "Stored";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (DomainRuleException exception)
            {
                store.Fail(pending.Id, exception.ErrorCode, true);
                capture?.Fail(exception); state = "Quarantined";
            }
            catch (Exception exception)
            {
                store.Fail(pending.Id, "edge.transport_unavailable", false);
                capture?.Fail("edge.transport_unavailable", "云端存储暂不可达，数据已保存在网关并等待重试。");
                logger.LogWarning("Edge delivery is deferred after {ErrorType}; pending data remains on disk.", exception.GetType().Name);
                break;
            }
            finally
            {
                if (capture is not null)
                {
                    using var traceTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    try { await capture.SaveAsync(state, traceTimeout.Token); }
                    catch (Exception error)
                    {
                        logger.LogWarning("Edge trace persistence was deferred ({ErrorType}).", error.GetType().Name);
                        try { store.SaveDiagnostic(capture.Snapshot(state)); }
                        catch (Exception local) { logger.LogError("Edge diagnostic capture failed ({ErrorType}).", local.GetType().Name); }
                    }
                }
            }
        }
        return count;
    }
}
