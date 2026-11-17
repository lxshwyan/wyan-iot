using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Rules;

namespace IoTPlatform.Adapters.InMemory;

public sealed class InMemoryRuleStore : IRuleStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, AutomationRule> _rules = [];

    public ValueTask AddAsync(AutomationRule rule, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_rules.Values.Any(item => item.TenantId == rule.TenantId && item.RuleKey == rule.RuleKey && item.Version == rule.Version))
                throw new DomainRuleException("rule.version_duplicate", "Rule version already exists.");
            _rules.Add(rule.Id, rule);
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateAsync(AutomationRule rule, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_rules.ContainsKey(rule.Id)) throw new DomainRuleException("rule.not_found", "Rule was not found.");
            _rules[rule.Id] = rule;
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<AutomationRule?> FindAsync(Guid tenantId, Guid ruleId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var rule = _rules.GetValueOrDefault(ruleId);
            return ValueTask.FromResult(rule?.TenantId == tenantId ? rule : null);
        }
    }

    public ValueTask<IReadOnlyList<AutomationRule>> ListPublishedAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AutomationRule>>(_rules.Values.Where(rule => rule.TenantId == tenantId && rule.Status == RuleStatus.Published).ToArray());
    }

    public ValueTask<IReadOnlyList<AutomationRule>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AutomationRule>>(_rules.Values.Where(rule => rule.TenantId == tenantId).OrderBy(rule => rule.RuleKey).ThenBy(rule => rule.Version).ToArray());
    }

    public ValueTask<IReadOnlyList<AutomationRule>> ListVersionsAsync(Guid tenantId, Guid ruleKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<AutomationRule>>(_rules.Values.Where(rule => rule.TenantId == tenantId && rule.RuleKey == ruleKey).OrderBy(rule => rule.Version).ToArray());
    }
}

public sealed class InMemoryRuleEvaluationStateStore : IRuleEvaluationStateStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid RuleId, Guid DeviceId), RuleEvaluationState> _states = [];

    public ValueTask<RuleEvaluationState?> FindAsync(Guid ruleId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_states.GetValueOrDefault((ruleId, deviceId)));
    }

    public ValueTask UpsertAsync(RuleEvaluationState state, long expectedRevision, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var current = _states.GetValueOrDefault((state.RuleId, state.DeviceId));
            if ((current?.Revision ?? 0) != expectedRevision)
                throw new DomainRuleException("rule.state_revision_conflict", "Rule evaluation state changed concurrently.");
            _states[(state.RuleId, state.DeviceId)] = state;
        }
        return ValueTask.CompletedTask;
    }
}

public sealed class InMemoryAlarmStore : IAlarmStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Alarm> _alarms = [];

    public ValueTask<AlarmQueryPage> QueryAsync(Guid tenantId, IReadOnlySet<Guid>? deviceIds, bool activeOnly, int offset, int limit, CancellationToken cancellationToken = default, AlarmQueryFilter? filter = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var matches = _alarms.Values.Where(alarm => alarm.TenantId == tenantId && (deviceIds is null || deviceIds.Contains(alarm.DeviceId))
                && (!activeOnly || alarm.Status is AlarmStatus.Active or AlarmStatus.Acknowledged)
                && (filter?.Status is null || alarm.Status == filter.Status) && !(filter?.ExcludedIds?.Contains(alarm.Id) ?? false)
                && (string.IsNullOrWhiteSpace(filter?.Search) || (alarm.AlarmType + " " + alarm.Message).Contains(filter.Search.Trim(), StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(alarm => alarm.LastOccurredAt).ThenBy(alarm => alarm.Id).ToArray();
            return ValueTask.FromResult(new AlarmQueryPage(matches.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 500)).ToArray(), matches.Length));
        }
    }

    public ValueTask<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_alarms.Values.Count(alarm => alarm.TenantId == tenantId && alarm.Status is AlarmStatus.Active or AlarmStatus.Acknowledged));
    }

    public ValueTask<Alarm?> FindAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            var alarm = _alarms.GetValueOrDefault(alarmId);
            return ValueTask.FromResult(alarm?.TenantId == tenantId ? alarm : null);
        }
    }

    public ValueTask<Alarm?> FindOpenAsync(Guid tenantId, Guid ruleId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult(_alarms.Values.FirstOrDefault(alarm =>
            alarm.TenantId == tenantId && (alarm.RuleId == ruleId || alarm.SceneId == ruleId) && alarm.DeviceId == deviceId
            && alarm.Status is AlarmStatus.Active or AlarmStatus.Acknowledged));
    }

    public ValueTask UpsertAsync(Alarm alarm, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) _alarms[alarm.Id] = alarm;
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<Alarm>> ListAsync(Guid tenantId, AlarmStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock) return ValueTask.FromResult<IReadOnlyList<Alarm>>(_alarms.Values
            .Where(alarm => alarm.TenantId == tenantId && (status is null || alarm.Status == status))
            .OrderByDescending(alarm => alarm.LastOccurredAt).Take(limit).ToArray());
    }
}
