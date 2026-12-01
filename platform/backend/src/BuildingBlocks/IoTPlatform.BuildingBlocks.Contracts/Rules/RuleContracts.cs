using System.Text.Json;

namespace IoTPlatform.BuildingBlocks.Contracts.Rules;

public sealed record RulePredicateDto(string PointId, string Operator, double Threshold);
public sealed record RuleConditionDto(Guid DeviceId, string PointId, string Operator, double Threshold, int RequiredSamples = 1,
    int DurationSeconds = 0, double? RecoveryThreshold = null, IReadOnlyList<RulePredicateDto>? AdditionalConditions = null,
    string MatchMode = "All", int MaximumSampleGapSeconds = 300);
public sealed record PreviewRuleRequest(IReadOnlyDictionary<string, JsonElement> Values);
public sealed record RuleLinkageDto(Guid DeviceId, string CommandType, JsonElement Parameters, int MaximumDepth = 3);
public sealed record CreateRuleRequest(
    Guid TenantId,
    string Name,
    string AlarmType,
    string Severity,
    RuleConditionDto Condition,
    int CooldownSeconds,
    int MaximumTriggersPerHour,
    RuleLinkageDto? Linkage,
    Guid? SourceRuleId = null);
public sealed record RuleResponse(
    Guid Id,
    Guid RuleKey,
    Guid TenantId,
    string Name,
    int Version,
    string Status,
    string AlarmType,
    string Severity,
    RuleConditionDto Condition,
    int CooldownSeconds,
    int MaximumTriggersPerHour,
    RuleLinkageDto? Linkage,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt);
public sealed record AlarmResponse(
    Guid Id,
    Guid TenantId,
    Guid RuleId,
    Guid DeviceId,
    string AlarmType,
    string Severity,
    string Status,
    string Message,
    string CorrelationId,
    int OccurrenceCount,
    DateTimeOffset FirstOccurredAt,
    DateTimeOffset LastOccurredAt,
    DateTimeOffset? AcknowledgedAt,
    string? AcknowledgedBy,
    DateTimeOffset? RecoveredAt,
    DateTimeOffset? ClosedAt, Guid? SceneId = null)
{
    public bool IncidentVisible { get; init; }
    public bool WorkOrderVisible { get; init; }
    public string? IncidentStatus { get; init; }
    public int? CurrentStage { get; init; }
    public DateTimeOffset? NextEscalationAt { get; init; }
    public Guid? WorkOrderId { get; init; }
    public string? WorkOrderNumber { get; init; }
}
public sealed record AcknowledgeAlarmRequest(string? Comment);
