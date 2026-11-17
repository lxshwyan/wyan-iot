using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Audit;

public enum AuditOutcome
{
    Succeeded = 1,
    Denied = 2,
    Failed = 3,
}

public sealed record AuditEvent(
    Guid Id,
    Guid? TenantId,
    string ActorSubjectId,
    string Action,
    string ResourceType,
    Guid? ResourceId,
    AuditOutcome Outcome,
    string TraceId,
    string? SourceIp,
    string? Summary,
    DateTimeOffset OccurredAt)
{
    public static AuditEvent Create(
        Guid id,
        Guid? tenantId,
        string actorSubjectId,
        string action,
        string resourceType,
        Guid? resourceId,
        AuditOutcome outcome,
        string traceId,
        string? sourceIp,
        string? summary,
        DateTimeOffset occurredAt)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(traceId))
        {
            throw new DomainRuleException("audit.identifier_required", "审计和链路标识不能为空。");
        }

        return new AuditEvent(
            id,
            tenantId,
            Normalize(actorSubjectId, 200, "audit.actor_invalid"),
            Normalize(action, 200, "audit.action_invalid"),
            Normalize(resourceType, 100, "audit.resource_type_invalid"),
            resourceId,
            outcome,
            Normalize(traceId, 128, "audit.trace_id_invalid"),
            NormalizeOptional(sourceIp, 64),
            NormalizeOptional(summary, 500),
            occurredAt);
    }

    private static string Normalize(string value, int maxLength, string code)
    {
        var normalized = value.Trim();
        if (normalized.Length is 0 || normalized.Length > maxLength)
        {
            throw new DomainRuleException(code, "审计文本字段长度无效。");
        }

        return normalized;
    }

    private static string? NormalizeOptional(string? value, int maxLength)
    {
        var normalized = value?.Trim();
        return string.IsNullOrEmpty(normalized) ? null : normalized[..Math.Min(normalized.Length, maxLength)];
    }
}
