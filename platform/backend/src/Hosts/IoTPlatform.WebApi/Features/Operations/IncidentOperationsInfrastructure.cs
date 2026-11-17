using IoTPlatform.Modules.Operations;
using IoTPlatform.Modules.Rules;

namespace IoTPlatform.WebApi;

internal sealed class AlarmOperationsObserver(OperationsService operations, NotificationService notifications) : IAlarmLifecycleObserver
{
    public async ValueTask ObserveAsync(
        Alarm alarm,
        AlarmLifecycleChange change,
        CancellationToken cancellationToken = default)
    {
        await operations.ObserveAlarmAsync(
            new AlarmOperationalSnapshot(
                alarm.TenantId,
                alarm.Id,
                alarm.DeviceId,
                alarm.Severity switch
                {
                    AlarmSeverity.Critical => OperationsSeverity.Critical,
                    AlarmSeverity.Warning => OperationsSeverity.Warning,
                    _ => OperationsSeverity.Info,
                },
                alarm.AlarmType,
                alarm.Message,
                alarm.CorrelationId,
                alarm.FirstOccurredAt,
                alarm.LastOccurredAt,
                change switch
                {
                    AlarmLifecycleChange.Active => AlarmLifecycleState.Active,
                    AlarmLifecycleChange.Acknowledged => AlarmLifecycleState.Acknowledged,
                    AlarmLifecycleChange.Recovered => AlarmLifecycleState.Recovered,
                    AlarmLifecycleChange.Closed => AlarmLifecycleState.Closed,
                    _ => throw new ArgumentOutOfRangeException(nameof(change)),
                },
                change == AlarmLifecycleChange.Acknowledged ? alarm.AcknowledgedBy : null),
            cancellationToken);
        await notifications.ObserveAlarmAsync(alarm, change, cancellationToken);
    }
}

internal sealed class AlarmEscalationWorker(
    IServiceScopeFactory scopes,
    ILogger<AlarmEscalationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<OperationsService>()
                    .ProcessDueEscalationsAsync(100, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Alarm escalation cycle failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
        }
    }
}
