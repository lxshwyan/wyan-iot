using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public enum CapabilityDataType
{
    Boolean = 1,
    Integer = 2,
    Decimal = 3,
    String = 4,
    Enumeration = 5,
    Timestamp = 6,
    Object = 7,
}

[Flags]
public enum PointAccessMode
{
    Read = 1,
    Write = 2,
    ReadWrite = Read | Write,
}

public enum SamplingMode
{
    None = 0,
    Poll = 1,
    Push = 2,
    Subscribe = 3,
    Calculated = 4,
}

public enum DataSensitivity
{
    Public = 1,
    Internal = 2,
    Confidential = 3,
    Secret = 4,
}

public enum CommandRiskLevel
{
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

public enum OfflineCommandPolicy
{
    Reject = 1,
    QueueUntilOnline = 2,
}

public enum CommandSuccessCriterion
{
    Accepted = 1,
    DeviceAcknowledged = 2,
    StateConfirmed = 3,
}

public sealed record PointDefinition(
    string PointId,
    string Name,
    CapabilityDataType DataType,
    PointAccessMode AccessMode,
    string? Unit,
    int? Precision,
    double Scale,
    double Offset,
    double? Minimum,
    double? Maximum,
    IReadOnlyDictionary<string, string>? EnumMap,
    SamplingMode SamplingMode,
    int? SamplingIntervalMilliseconds,
    double? Deadband,
    string QualityPolicy,
    DataSensitivity Sensitivity,
    string? Address = null,
    int Length = 0)
{
    public static PointDefinition Create(
        string pointId,
        string name,
        CapabilityDataType dataType,
        PointAccessMode accessMode,
        string? unit = null,
        int? precision = null,
        double scale = 1,
        double offset = 0,
        double? minimum = null,
        double? maximum = null,
        IReadOnlyDictionary<string, string>? enumMap = null,
        SamplingMode samplingMode = SamplingMode.None,
        int? samplingIntervalMilliseconds = null,
        double? deadband = null,
        string qualityPolicy = "accept",
        DataSensitivity sensitivity = DataSensitivity.Internal,
        string? address = null,
        int length = 0)
    {
        CapabilityIdentifier.EnsureValid(pointId, "product.point_id_invalid");
        EnsureName(name, "product.point_name_invalid");
        if (!Enum.IsDefined(dataType)
            || accessMode == 0
            || (accessMode & ~(PointAccessMode.Read | PointAccessMode.Write)) != 0)
        {
            throw new DomainRuleException("product.point_type_invalid", "点位数据类型或访问模式无效。");
        }

        if (!Enum.IsDefined(samplingMode)) throw new DomainRuleException("product.sampling_mode_invalid", "采集方式无效。");
        if (samplingMode == SamplingMode.Calculated && (accessMode != PointAccessMode.Read || scale != 1 || offset != 0
            || dataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal)))
            throw new DomainRuleException("product.calculated_point_invalid", "计算点必须是只读数值，换算系数为1、偏移为0。");
        if (precision is < 0 or > 12 || !double.IsFinite(scale) || scale == 0 || !double.IsFinite(offset))
        {
            throw new DomainRuleException("product.point_numeric_invalid", "点位精度、缩放或偏移无效。");
        }

        if (minimum is { } min && maximum is { } max && min > max)
        {
            throw new DomainRuleException("product.point_range_invalid", "点位最小值不能大于最大值。");
        }

        if (samplingIntervalMilliseconds is < 100 or > 86_400_000 || deadband is < 0 || deadband is { } band && (!double.IsFinite(band) || dataType is not (CapabilityDataType.Integer or CapabilityDataType.Decimal)))
        {
            throw new DomainRuleException("product.point_sampling_invalid", "采集周期须为100毫秒至24小时，死区须为有限的非负数且仅用于数值点。");
        }

        var policy = string.IsNullOrWhiteSpace(qualityPolicy) ? "accept" : qualityPolicy.Trim();
        if (policy is not ("accept" or "good-only" or "good-or-uncertain"))
            throw new DomainRuleException("product.point_quality_policy_invalid", "历史品质策略无效。");

        if (address?.Length > 256 || length is < 0 or > 65_535)
            throw new DomainRuleException("product.point_address_invalid", "点位协议地址不能超过 256 字符，长度必须在 0 到 65535 之间。");

        if (dataType == CapabilityDataType.Enumeration && (enumMap is null || enumMap.Count == 0))
        {
            throw new DomainRuleException("product.point_enum_required", "枚举点位必须提供枚举映射。");
        }

        return new PointDefinition(
            pointId,
            name.Trim(),
            dataType,
            accessMode,
            string.IsNullOrWhiteSpace(unit) ? null : unit.Trim(),
            precision,
            scale,
            offset,
            minimum,
            maximum,
            enumMap is null
                ? null
                : new SortedDictionary<string, string>(
                    enumMap.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal),
                    StringComparer.Ordinal),
            samplingMode,
            samplingIntervalMilliseconds,
            deadband,
            policy,
            sensitivity,
            string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            length);
    }

    private static void EnsureName(string name, string code)
    {
        var normalized = name?.Trim() ?? string.Empty;
        if (normalized.Length is 0 or > 128)
        {
            throw new DomainRuleException(code, "能力显示名称长度必须在 1 到 128 之间。");
        }
    }
}

public sealed record EventDefinition(
    string EventType,
    string Name,
    string PayloadSchema,
    DataSensitivity Sensitivity)
{
    public static EventDefinition Create(
        string eventType,
        string name,
        string payloadSchema,
        DataSensitivity sensitivity = DataSensitivity.Internal)
    {
        CapabilityIdentifier.EnsureValid(eventType, "product.event_type_invalid");
        EnsureDisplayName(name, "product.event_name_invalid");
        return new EventDefinition(
            eventType,
            name.Trim(),
            ProductProfile.NormalizeJsonObject(payloadSchema, "product.event_schema_invalid"),
            sensitivity);
    }

    private static void EnsureDisplayName(string value, string code)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > 128)
        {
            throw new DomainRuleException(code, "事件名称长度必须在 1 到 128 之间。");
        }
    }
}

public sealed record FunctionDefinition(
    string FunctionId,
    string Name,
    string InputSchema,
    CommandRiskLevel RiskLevel,
    string MutualExclusionScope,
    int TimeoutMilliseconds,
    OfflineCommandPolicy OfflinePolicy,
    bool Idempotent,
    bool Retryable,
    CommandSuccessCriterion SuccessCriterion,
    string? ReadbackExpression)
{
    public static FunctionDefinition Create(
        string functionId,
        string name,
        string inputSchema,
        CommandRiskLevel riskLevel,
        string mutualExclusionScope,
        int timeoutMilliseconds,
        OfflineCommandPolicy offlinePolicy,
        bool idempotent,
        bool retryable,
        CommandSuccessCriterion successCriterion,
        string? readbackExpression = null)
    {
        CapabilityIdentifier.EnsureValid(functionId, "product.function_id_invalid");
        if (functionId.StartsWith("platform.", StringComparison.Ordinal))
            throw new DomainRuleException("product.function_reserved", "platform.命名空间由平台内置功能保留。");
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 128)
        {
            throw new DomainRuleException("product.function_name_invalid", "功能名称长度必须在 1 到 128 之间。");
        }

        if (timeoutMilliseconds is < 100 or > 3_600_000)
        {
            throw new DomainRuleException("product.function_timeout_invalid", "功能执行超时必须在 100 毫秒到 1 小时之间。");
        }

        if (string.IsNullOrWhiteSpace(mutualExclusionScope)
            || mutualExclusionScope.Trim().Length > 128)
        {
            throw new DomainRuleException(
                "product.function_mutex_invalid",
                "功能互斥范围不能为空且不能超过 128 个字符。");
        }

        if (retryable && !idempotent)
        {
            throw new DomainRuleException(
                "product.function_retry_unsafe",
                "非幂等功能不能声明自动重试。");
        }

        return new FunctionDefinition(
            functionId,
            name.Trim(),
            ProductProfile.NormalizeJsonObject(
                inputSchema,
                "product.function_schema_invalid"),
            riskLevel,
            mutualExclusionScope.Trim(),
            timeoutMilliseconds,
            offlinePolicy,
            idempotent,
            retryable,
            successCriterion,
            string.IsNullOrWhiteSpace(readbackExpression) ? null : readbackExpression.Trim());
    }
}

internal static class CapabilityIdentifier
{
    public static void EnsureValid(string value, string code)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is 0 or > 128
            || !char.IsLower(normalized[0])
            || normalized.Any(character =>
                !char.IsLower(character)
                && !char.IsDigit(character)
                && character is not '.' and not '_' and not '-'))
        {
            throw new DomainRuleException(
                code,
                "稳定能力标识必须以小写字母开头，且仅包含小写字母、数字、点、下划线和连字符。");
        }
    }
}

public sealed record ProfileCompatibilityIssue(string Code, string Path, string Message);

public sealed record ProfileCompatibilityReport(
    bool BackwardCompatible,
    IReadOnlyList<ProfileCompatibilityIssue> Issues);

public static class ProfileCompatibility
{
    public static ProfileCompatibilityReport Compare(ProductProfile previous, ProductProfile candidate)
    {
        if (previous.ProfileKey != candidate.ProfileKey || previous.TenantId != candidate.TenantId)
        {
            throw new DomainRuleException(
                "product.compatibility_scope_invalid",
                "只能比较同一租户、同一 Profile 的版本。");
        }

        var issues = new List<ProfileCompatibilityIssue>();
        ComparePoints("properties", previous.Properties, candidate.Properties, issues);
        CompareStableIds(
            "events",
            previous.Events.Select(item => item.EventType),
            candidate.Events.Select(item => item.EventType),
            issues);
        CompareStableIds(
            "functions",
            previous.Functions.Select(item => item.FunctionId),
            candidate.Functions.Select(item => item.FunctionId),
            issues);
        return new ProfileCompatibilityReport(issues.Count == 0, issues);
    }

    private static void ComparePoints(
        string path,
        IReadOnlyList<PointDefinition> previous,
        IReadOnlyList<PointDefinition> candidate,
        List<ProfileCompatibilityIssue> issues)
    {
        var next = candidate.ToDictionary(point => point.PointId, StringComparer.Ordinal);
        foreach (var point in previous)
        {
            if (!next.TryGetValue(point.PointId, out var candidatePoint))
            {
                issues.Add(new("capability.removed", $"{path}.{point.PointId}", "稳定能力已被删除。"));
            }
            else if (candidatePoint.DataType != point.DataType)
            {
                issues.Add(new("capability.type_changed", $"{path}.{point.PointId}", "稳定能力的数据类型已改变。"));
            }
        }
    }

    private static void CompareStableIds(
        string path,
        IEnumerable<string> previous,
        IEnumerable<string> candidate,
        List<ProfileCompatibilityIssue> issues)
    {
        var next = candidate.ToHashSet(StringComparer.Ordinal);
        foreach (var identifier in previous.Where(identifier => !next.Contains(identifier)))
        {
            issues.Add(new("capability.removed", $"{path}.{identifier}", "稳定能力已被删除。"));
        }
    }
}
