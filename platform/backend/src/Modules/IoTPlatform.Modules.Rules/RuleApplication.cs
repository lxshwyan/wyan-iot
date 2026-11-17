using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;

namespace IoTPlatform.Modules.Rules;

public interface IRuleStore
{
    ValueTask AddAsync(AutomationRule rule, CancellationToken cancellationToken = default);
    ValueTask UpdateAsync(AutomationRule rule, CancellationToken cancellationToken = default);
    ValueTask<AutomationRule?> FindAsync(Guid tenantId, Guid ruleId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AutomationRule>> ListPublishedAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AutomationRule>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<AutomationRule>> ListVersionsAsync(Guid tenantId, Guid ruleKey, CancellationToken cancellationToken = default);
}

public interface IRuleEvaluationStateStore
{
    ValueTask<RuleEvaluationState?> FindAsync(Guid ruleId, Guid deviceId, CancellationToken cancellationToken = default);
    ValueTask UpsertAsync(RuleEvaluationState state, long expectedRevision, CancellationToken cancellationToken = default);
}

public interface IAlarmStore
{
    ValueTask<AlarmQueryPage> QueryAsync(Guid tenantId, IReadOnlySet<Guid>? deviceIds, bool activeOnly, int offset, int limit, CancellationToken cancellationToken = default, AlarmQueryFilter? filter = null);
    ValueTask<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken = default);
    ValueTask<Alarm?> FindAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default);
    ValueTask<Alarm?> FindOpenAsync(Guid tenantId, Guid ruleId, Guid deviceId, CancellationToken cancellationToken = default);
    ValueTask UpsertAsync(Alarm alarm, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<Alarm>> ListAsync(Guid tenantId, AlarmStatus? status, int limit, CancellationToken cancellationToken = default);
}

public sealed record AlarmQueryPage(IReadOnlyList<Alarm> Items, int Total);
public sealed record AlarmQueryFilter(AlarmStatus? Status = null, string? Search = null, IReadOnlySet<Guid>? ExcludedIds = null);

public sealed record RuleCommandRequest(
    Guid TenantId,
    Guid RuleId,
    Guid DeviceId,
    string CommandType,
    JsonElement Parameters,
    string CorrelationId,
    int LinkageDepth);

public interface IRuleCommandSink
{
    ValueTask<Guid?> SubmitAsync(RuleCommandRequest request, CancellationToken cancellationToken = default);
}

public enum AlarmLifecycleChange { Active = 1, Acknowledged = 2, Recovered = 3, Closed = 4 }

public interface IAlarmLifecycleObserver
{
    ValueTask ObserveAsync(
        Alarm alarm,
        AlarmLifecycleChange change,
        CancellationToken cancellationToken = default);
}

public sealed class NullAlarmLifecycleObserver : IAlarmLifecycleObserver
{
    public ValueTask ObserveAsync(
        Alarm alarm,
        AlarmLifecycleChange change,
        CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
}

public sealed class NullRuleCommandSink : IRuleCommandSink
{
    public ValueTask<Guid?> SubmitAsync(RuleCommandRequest request, CancellationToken cancellationToken = default) => ValueTask.FromResult<Guid?>(null);
}

public sealed class RuleService(IRuleStore store, TimeProvider timeProvider)
{
    public async ValueTask<AutomationRule> CreateAsync(
        Guid tenantId, string name, string alarmType, AlarmSeverity severity, RuleCondition condition,
        int cooldownSeconds, int maximumTriggersPerHour, RuleLinkage? linkage,
        CancellationToken cancellationToken = default,
        Guid? sourceRuleId = null)
    {
        AutomationRule? source = null;
        var nextVersion = 1;
        if (sourceRuleId is Guid sourceId)
        {
            source = await GetRequiredAsync(tenantId, sourceId, cancellationToken);
            var versions = await store.ListVersionsAsync(tenantId, source.RuleKey, cancellationToken);
            nextVersion = versions.Max(item => item.Version) + 1;
        }
        var rule = AutomationRule.CreateDraft(Guid.NewGuid(), tenantId, name, alarmType, severity, condition,
            cooldownSeconds, maximumTriggersPerHour, linkage, timeProvider.GetUtcNow(), source?.RuleKey, nextVersion);
        await store.AddAsync(rule, cancellationToken);
        return rule;
    }

    public async ValueTask<AutomationRule> GetRequiredAsync(Guid tenantId, Guid ruleId, CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, ruleId, cancellationToken) ?? throw new ResourceNotFoundException("rule.not_found", "规则不存在。");

    public async ValueTask<AutomationRule> PublishAsync(Guid tenantId, Guid ruleId, CancellationToken cancellationToken = default)
    {
        var rule = await store.FindAsync(tenantId, ruleId, cancellationToken)
            ?? throw new DomainRuleException("rule.not_found", "Rule was not found.");
        var versions = await store.ListVersionsAsync(tenantId, rule.RuleKey, cancellationToken);
        foreach (var current in versions.Where(item => item.Status == RuleStatus.Published))
            await store.UpdateAsync(current.Deprecate(), cancellationToken);
        var published = rule.Publish(timeProvider.GetUtcNow());
        await store.UpdateAsync(published, cancellationToken);
        return published;
    }

    public async ValueTask<AutomationRule> DeprecateAsync(Guid tenantId, Guid ruleId, CancellationToken cancellationToken = default)
    {
        var rule = (await GetRequiredAsync(tenantId, ruleId, cancellationToken)).Deprecate();
        await store.UpdateAsync(rule, cancellationToken);
        return rule;
    }

    public ValueTask<IReadOnlyList<AutomationRule>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, cancellationToken);

    public async ValueTask<AutomationRule> RollbackAsync(Guid tenantId, Guid targetRuleId, CancellationToken cancellationToken = default)
    {
        var target = await store.FindAsync(tenantId, targetRuleId, cancellationToken)
            ?? throw new DomainRuleException("rule.not_found", "Rule was not found.");
        var versions = await store.ListVersionsAsync(tenantId, target.RuleKey, cancellationToken);
        var next = AutomationRule.CreateDraft(
            Guid.NewGuid(), tenantId, target.Name, target.AlarmType, target.Severity, target.Condition,
            target.CooldownSeconds, target.MaximumTriggersPerHour, target.Linkage, timeProvider.GetUtcNow(),
            target.RuleKey, versions.Max(rule => rule.Version) + 1);
        await store.AddAsync(next, cancellationToken);
        return await PublishAsync(tenantId, next.Id, cancellationToken);
    }
}

public sealed class RuleEngine(
    IRuleStore rules,
    IRuleEvaluationStateStore states,
    IAlarmStore alarms,
    IRuleCommandSink commands,
    TimeProvider timeProvider,
    IPlatformRealtimePublisher realtimePublisher,
    IAlarmLifecycleObserver alarmLifecycleObserver)
{
    public async ValueTask EvaluateAsync(DeviceMessageEnvelope message, int linkageDepth = 0, CancellationToken cancellationToken = default)
    {
        if (message.Kind is not DeviceMessageKind.Telemetry and not DeviceMessageKind.State)
            return;
        var now = timeProvider.GetUtcNow();
        foreach (var rule in await rules.ListPublishedAsync(message.TenantId, cancellationToken))
        {
            // Legacy rules without an explicit source device fail closed instead of matching every device.
            if (rule.Condition.DeviceId == Guid.Empty || rule.Condition.DeviceId != message.DeviceId) continue;
            var pointIds = new[] { rule.Condition.PointId }.Concat((rule.Condition.AdditionalConditions ?? []).Select(p => p.PointId));
            var metadata = pointIds.Select(message.MetadataFor).ToArray();
            var sampleAt = metadata.Max(p => p.ObservedAt);
            var invalidQuality = metadata.Any(p => p.Quality is TelemetryQuality.Bad or TelemetryQuality.Offline)
                || sampleAt - metadata.Min(p => p.ObservedAt) > TimeSpan.FromSeconds(rule.Condition.MaximumSampleGapSeconds);
            var current = await states.FindAsync(rule.Id, message.DeviceId, cancellationToken)
                ?? new RuleEvaluationState(rule.Id, message.DeviceId, 0, null, new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero), 0, null, 0);
            if (current.LastCorrelationId == message.CorrelationId || current.LastSampleAt is { } lastSample && sampleAt < lastSample) continue;
            var match = invalidQuality ? null : rule.Condition.Evaluate(message.Payload);
            if (match is null)
            {
                await states.UpsertAsync(current with { ConsecutiveMatches = 0, MatchStartedAt = null, LastSampleAt = sampleAt, LastCorrelationId = message.CorrelationId, Revision = current.Revision + 1 }, current.Revision, cancellationToken);
                continue;
            }
            var gapExceeded = current.LastSampleAt is { } previous && sampleAt - previous > TimeSpan.FromSeconds(rule.Condition.MaximumSampleGapSeconds);
            if (now - current.HourWindowStart >= TimeSpan.FromHours(1))
                current = current with { HourWindowStart = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero), HourTriggerCount = 0 };

            if (!match.Matches)
            {
                var reset = current with { ConsecutiveMatches = 0, MatchStartedAt = null, LastSampleAt = sampleAt, LastCorrelationId = message.CorrelationId, Revision = current.Revision + 1 };
                await states.UpsertAsync(reset, current.Revision, cancellationToken);
                var open = await alarms.FindOpenAsync(message.TenantId, rule.Id, message.DeviceId, cancellationToken);
                if (open is not null && match.Recovered)
                {
                    var recovered = open.Recover(now);
                    await alarms.UpsertAsync(recovered, cancellationToken);
                    await PublishAlarmAsync(recovered, AlarmLifecycleChange.Recovered, cancellationToken);
                }
                continue;
            }

            var matches = Math.Min((gapExceeded ? 0 : current.ConsecutiveMatches) + 1, rule.Condition.RequiredSamples);
            var startedAt = gapExceeded ? sampleAt : current.MatchStartedAt ?? sampleAt;
            var durationPassed = sampleAt - startedAt >= TimeSpan.FromSeconds(rule.Condition.DurationSeconds);
            var cooldownPassed = current.LastTriggeredAt is null || now - current.LastTriggeredAt >= TimeSpan.FromSeconds(rule.CooldownSeconds);
            var frequencyAllowed = current.HourTriggerCount < rule.MaximumTriggersPerHour;
            var shouldTrigger = matches >= rule.Condition.RequiredSamples && durationPassed && cooldownPassed && frequencyAllowed;
            var updated = current with
            {
                ConsecutiveMatches = matches,
                MatchStartedAt = startedAt,
                LastSampleAt = sampleAt,
                LastTriggeredAt = shouldTrigger ? now : current.LastTriggeredAt,
                HourTriggerCount = shouldTrigger ? current.HourTriggerCount + 1 : current.HourTriggerCount,
                LastCorrelationId = message.CorrelationId,
                Revision = current.Revision + 1
            };
            await states.UpsertAsync(updated, current.Revision, cancellationToken);
            if (!shouldTrigger) continue;

            var text = $"{rule.Condition.PointId} {rule.Condition.Operator} {rule.Condition.Threshold}";
            var alarm = await alarms.FindOpenAsync(message.TenantId, rule.Id, message.DeviceId, cancellationToken);
            alarm = alarm is null
                ? new Alarm(Guid.NewGuid(), message.TenantId, rule.Id, message.DeviceId, rule.AlarmType, rule.Severity,
                    AlarmStatus.Active, text, message.CorrelationId, 1, now, now, null, null, null, null)
                : alarm.Occur(message.CorrelationId, text, now);
            await alarms.UpsertAsync(alarm, cancellationToken);
            await PublishAlarmAsync(alarm, AlarmLifecycleChange.Active, cancellationToken);

            if (rule.Linkage is { } linkage && linkageDepth < linkage.MaximumDepth)
            {
                await commands.SubmitAsync(new RuleCommandRequest(
                    message.TenantId, rule.Id, linkage.DeviceId, linkage.CommandType, linkage.Parameters,
                    message.CorrelationId, linkageDepth + 1), cancellationToken);
            }
        }
    }

    private async ValueTask PublishAlarmAsync(
        Alarm alarm,
        AlarmLifecycleChange change,
        CancellationToken cancellationToken)
    {
        await realtimePublisher.PublishAsync(new PlatformRealtimeEvent(
            alarm.TenantId,
            "alarm.updated",
            "alarm",
            alarm.Id,
            alarm.CorrelationId,
            timeProvider.GetUtcNow(),
            JsonSerializer.SerializeToElement(new
            {
                id = alarm.Id,
                ruleId = alarm.RuleId,
                deviceId = alarm.DeviceId,
                alarmType = alarm.AlarmType,
                severity = alarm.Severity.ToString(),
                status = alarm.Status.ToString(),
                message = alarm.Message,
                occurrenceCount = alarm.OccurrenceCount,
                lastOccurredAt = alarm.LastOccurredAt
            })), cancellationToken);
        await alarmLifecycleObserver.ObserveAsync(alarm, change, cancellationToken);
    }
}

public sealed class AlarmService(
    IAlarmStore store,
    TimeProvider timeProvider,
    IAlarmLifecycleObserver alarmLifecycleObserver)
{
    public ValueTask<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken = default) => store.CountActiveAsync(tenantId, cancellationToken);
    public ValueTask<IReadOnlyList<Alarm>> ListAsync(Guid tenantId, AlarmStatus? status, int limit, CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, status, Math.Clamp(limit, 1, 1_000), cancellationToken);

    public async ValueTask<Alarm> GetRequiredAsync(
        Guid tenantId,
        Guid alarmId,
        CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, alarmId, cancellationToken)
        ?? throw new ResourceNotFoundException("alarm.not_found", "Alarm was not found.");

    public async ValueTask<Alarm> AcknowledgeAsync(Guid tenantId, Guid alarmId, string actor, CancellationToken cancellationToken = default)
    {
        var alarm = await store.FindAsync(tenantId, alarmId, cancellationToken)
            ?? throw new DomainRuleException("alarm.not_found", "Alarm was not found.");
        var updated = alarm.Acknowledge(actor, timeProvider.GetUtcNow());
        await store.UpsertAsync(updated, cancellationToken);
        await alarmLifecycleObserver.ObserveAsync(updated, AlarmLifecycleChange.Acknowledged, cancellationToken);
        return updated;
    }

    public async ValueTask<Alarm> CloseAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default)
    {
        var alarm = await store.FindAsync(tenantId, alarmId, cancellationToken)
            ?? throw new DomainRuleException("alarm.not_found", "Alarm was not found.");
        var updated = alarm.Close(timeProvider.GetUtcNow());
        await store.UpsertAsync(updated, cancellationToken);
        await alarmLifecycleObserver.ObserveAsync(updated, AlarmLifecycleChange.Closed, cancellationToken);
        return updated;
    }
}
