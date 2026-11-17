using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Rules;

public enum RuleStatus { Draft = 1, Published = 2, Deprecated = 3 }
public enum RuleComparison { GreaterThan = 1, GreaterThanOrEqual = 2, LessThan = 3, LessThanOrEqual = 4, Equal = 5, NotEqual = 6 }
public enum AlarmSeverity { Info = 1, Warning = 2, Critical = 3 }
public enum AlarmStatus { Active = 1, Acknowledged = 2, Recovered = 3, Closed = 4 }

public enum RuleMatchMode { All = 1, Any = 2 }
public sealed record RuleMatchResult(bool Matches, bool Recovered);

public sealed record RulePredicate(string PointId, RuleComparison Operator, double Threshold)
{
    public bool Evaluate(double number) => Operator switch
    {
        RuleComparison.GreaterThan => number > Threshold,
        RuleComparison.GreaterThanOrEqual => number >= Threshold,
        RuleComparison.LessThan => number < Threshold,
        RuleComparison.LessThanOrEqual => number <= Threshold,
        RuleComparison.Equal => Math.Abs(number - Threshold) < 0.0000001,
        RuleComparison.NotEqual => Math.Abs(number - Threshold) >= 0.0000001,
        _ => false
    };
}

public sealed record RuleCondition(
    Guid DeviceId, string PointId, RuleComparison Operator, double Threshold, int RequiredSamples,
    int DurationSeconds = 0, double? RecoveryThreshold = null,
    IReadOnlyList<RulePredicate>? AdditionalConditions = null, RuleMatchMode MatchMode = RuleMatchMode.All,
    int MaximumSampleGapSeconds = 300)
{
    public static RuleCondition Create(Guid deviceId, string pointId, RuleComparison operation, double threshold, int requiredSamples,
        int durationSeconds = 0, double? recoveryThreshold = null, IReadOnlyList<RulePredicate>? additionalConditions = null,
        RuleMatchMode matchMode = RuleMatchMode.All, int maximumSampleGapSeconds = 300)
    {
        if (deviceId == Guid.Empty || string.IsNullOrWhiteSpace(pointId) || pointId.Length > 200 || !double.IsFinite(threshold)
            || !Enum.IsDefined(operation) || !Enum.IsDefined(matchMode) || requiredSamples is < 1 or > 10_000
            || durationSeconds is < 0 or > 86_400 || maximumSampleGapSeconds is < 1 or > 86_400)
            throw new DomainRuleException("rule.condition_invalid", "规则条件、持续时间或采样间隔无效。");
        if (recoveryThreshold is { } recovery && (!double.IsFinite(recovery) || operation switch
        {
            RuleComparison.GreaterThan or RuleComparison.GreaterThanOrEqual => recovery >= threshold,
            RuleComparison.LessThan or RuleComparison.LessThanOrEqual => recovery <= threshold,
            _ => true
        })) throw new DomainRuleException("rule.recovery_threshold_invalid", "高于阈值的规则需设置更低的恢复值；低于阈值的规则需设置更高的恢复值。");
        if (additionalConditions?.Count > 7 || additionalConditions?.Any(item => string.IsNullOrWhiteSpace(item.PointId) || item.PointId.Length > 200 || !Enum.IsDefined(item.Operator) || !double.IsFinite(item.Threshold)) == true)
            throw new DomainRuleException("rule.additional_conditions_invalid", "最多添加 7 个有效的附加数值条件。");
        return new RuleCondition(deviceId, pointId.Trim(), operation, threshold, requiredSamples, durationSeconds, recoveryThreshold,
            additionalConditions?.Select(item => item with { PointId = item.PointId.Trim() }).ToArray(), matchMode, maximumSampleGapSeconds);
    }

    public bool Evaluate(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
        && double.IsFinite(number) && new RulePredicate(PointId, Operator, Threshold).Evaluate(number);

    // All inputs must belong to the same device report. Missing or invalid data never recovers an alarm.
    public RuleMatchResult? Evaluate(IReadOnlyDictionary<string, JsonElement> payload)
    {
        var predicates = new[] { new RulePredicate(PointId, Operator, Threshold) }.Concat(AdditionalConditions ?? []).ToArray();
        var matches = new List<bool>();
        double primaryValue = 0;
        foreach (var predicate in predicates)
        {
            if (!payload.TryGetValue(predicate.PointId, out var value) || value.ValueKind != JsonValueKind.Number
                || !value.TryGetDouble(out var number) || !double.IsFinite(number)) return null;
            if (matches.Count == 0) primaryValue = number;
            matches.Add(predicate.Evaluate(number));
        }
        var primaryRecovered = RecoveryThreshold is not { } recovery ? !matches[0] : Operator switch
        {
            RuleComparison.GreaterThan or RuleComparison.GreaterThanOrEqual => primaryValue <= recovery,
            RuleComparison.LessThan or RuleComparison.LessThanOrEqual => primaryValue >= recovery,
            _ => !matches[0]
        };
        return new RuleMatchResult(
            MatchMode == RuleMatchMode.All ? matches.All(value => value) : matches.Any(value => value),
            MatchMode == RuleMatchMode.All ? primaryRecovered || matches.Skip(1).Any(value => !value) : primaryRecovered && matches.Skip(1).All(value => !value));
    }
}

public sealed record RuleLinkage(Guid DeviceId, string CommandType, JsonElement Parameters, int MaximumDepth)
{
    public static RuleLinkage Create(Guid deviceId, string commandType, JsonElement parameters, int maximumDepth)
    {
        if (deviceId == Guid.Empty || string.IsNullOrWhiteSpace(commandType) || commandType.Length > 128 || maximumDepth is < 1 or > 8)
            throw new DomainRuleException("rule.linkage_invalid", "Rule linkage is invalid.");
        return new RuleLinkage(deviceId, commandType.Trim(), parameters.Clone(), maximumDepth);
    }
}

public sealed record AutomationRule(
    Guid Id,
    Guid RuleKey,
    Guid TenantId,
    string Name,
    int Version,
    RuleStatus Status,
    string AlarmType,
    AlarmSeverity Severity,
    RuleCondition Condition,
    int CooldownSeconds,
    int MaximumTriggersPerHour,
    RuleLinkage? Linkage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt)
{
    public static AutomationRule CreateDraft(
        Guid id, Guid tenantId, string name, string alarmType, AlarmSeverity severity,
        RuleCondition condition, int cooldownSeconds, int maximumTriggersPerHour,
        RuleLinkage? linkage, DateTimeOffset now, Guid? ruleKey = null, int version = 1)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(alarmType))
            throw new DomainRuleException("rule.definition_invalid", "Rule identifiers, name and alarm type are required.");
        condition = RuleCondition.Create(condition.DeviceId, condition.PointId, condition.Operator, condition.Threshold, condition.RequiredSamples,
            condition.DurationSeconds, condition.RecoveryThreshold, condition.AdditionalConditions, condition.MatchMode, condition.MaximumSampleGapSeconds);
        if (cooldownSeconds is < 0 or > 86_400 || maximumTriggersPerHour is < 1 or > 100_000 || version < 1)
            throw new DomainRuleException("rule.limits_invalid", "Rule cooldown, frequency or version is invalid.");
        return new AutomationRule(id, ruleKey ?? id, tenantId, name.Trim(), version, RuleStatus.Draft, alarmType.Trim(), severity,
            condition, cooldownSeconds, maximumTriggersPerHour, linkage, now, null);
    }

    public AutomationRule Publish(DateTimeOffset now) => Status == RuleStatus.Draft
        ? this with { Status = RuleStatus.Published, PublishedAt = now }
        : throw new DomainRuleException("rule.publish_invalid", "Only draft rules can be published.");

    public AutomationRule Deprecate() => Status == RuleStatus.Published
        ? this with { Status = RuleStatus.Deprecated }
        : throw new DomainRuleException("rule.deprecate_invalid", "Only published rules can be deprecated.");
}

public sealed record RuleEvaluationState(
    Guid RuleId,
    Guid DeviceId,
    int ConsecutiveMatches,
    DateTimeOffset? LastTriggeredAt,
    DateTimeOffset HourWindowStart,
    int HourTriggerCount,
    string? LastCorrelationId,
    long Revision,
    DateTimeOffset? MatchStartedAt = null,
    DateTimeOffset? LastSampleAt = null);

public sealed record Alarm(
    Guid Id,
    Guid TenantId,
    Guid RuleId,
    Guid DeviceId,
    string AlarmType,
    AlarmSeverity Severity,
    AlarmStatus Status,
    string Message,
    string CorrelationId,
    int OccurrenceCount,
    DateTimeOffset FirstOccurredAt,
    DateTimeOffset LastOccurredAt,
    DateTimeOffset? AcknowledgedAt,
    string? AcknowledgedBy,
    DateTimeOffset? RecoveredAt,
    DateTimeOffset? ClosedAt,
    Guid? SceneId = null)
{
    public Alarm Occur(string correlationId, string message, DateTimeOffset now) => this with
    {
        Status = AlarmStatus.Active,
        CorrelationId = correlationId,
        Message = message,
        OccurrenceCount = OccurrenceCount + 1,
        LastOccurredAt = now,
        RecoveredAt = null,
        ClosedAt = null
    };

    public Alarm Acknowledge(string actor, DateTimeOffset now) => Status is AlarmStatus.Active
        ? this with { Status = AlarmStatus.Acknowledged, AcknowledgedAt = now, AcknowledgedBy = actor }
        : throw new DomainRuleException("alarm.acknowledge_invalid", "Only active alarms can be acknowledged.");

    public Alarm Recover(DateTimeOffset now) => Status is AlarmStatus.Active or AlarmStatus.Acknowledged
        ? this with { Status = AlarmStatus.Recovered, RecoveredAt = now }
        : this;

    public Alarm Close(DateTimeOffset now) => Status == AlarmStatus.Recovered
        ? this with { Status = AlarmStatus.Closed, ClosedAt = now }
        : throw new DomainRuleException("alarm.close_invalid", "Only recovered alarms can be closed.");
}
