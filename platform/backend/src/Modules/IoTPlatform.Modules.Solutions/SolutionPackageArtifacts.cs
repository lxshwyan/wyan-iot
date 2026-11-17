using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Solutions;

public enum SolutionPackageKind
{
    Standard = 1,
    CustomerOverlay = 2,
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SolutionPackageArtifact(
    int SchemaVersion,
    string Kind,
    string PackageId,
    string Version,
    string Name,
    string Category,
    string Description,
    string? BasePackageId,
    string? BasePackageVersion,
    IReadOnlyList<string> RequiredDriverIds,
    IReadOnlyList<SolutionProductBlueprint> Products,
    IReadOnlyList<SolutionGroupBlueprint> Groups,
    string DashboardName,
    IReadOnlyList<SolutionDashboardWidgetBlueprint> DashboardWidgets,
    IReadOnlyList<SolutionTaskBlueprint> NextTasks,
    string DigestSha256)
{
    public SolutionPackageDefinition ToDefinition() => new(
        PackageId,
        Version,
        Name,
        Category,
        Description,
        RequiredDriverIds,
        Products,
        Groups,
        DashboardName,
        DashboardWidgets,
        NextTasks);
}

public sealed record SolutionPackageRegistration(
    Guid Id,
    Guid TenantId,
    SolutionPackageKind Kind,
    string? BasePackageId,
    string? BasePackageVersion,
    SolutionPackageDefinition Definition,
    string DigestSha256,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public interface ISolutionPackageStore
{
    ValueTask<SolutionPackageRegistration> GetOrCreateAsync(
        SolutionPackageRegistration candidate,
        CancellationToken cancellationToken = default);

    ValueTask<SolutionPackageRegistration?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SolutionPackageRegistration>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);
}

public static partial class SolutionPackageArtifacts
{
    public const int CurrentSchemaVersion = 1;
    public const int MaximumArtifactBytes = 512 * 1024;

    public static SolutionPackageArtifact Create(
        SolutionPackageDefinition definition,
        SolutionPackageKind kind = SolutionPackageKind.Standard,
        string? basePackageId = null,
        string? basePackageVersion = null)
    {
        ValidateDefinition(definition);
        ValidateBase(kind, basePackageId, basePackageVersion);
        var unsigned = new SolutionPackageArtifact(
            CurrentSchemaVersion,
            kind.ToString(),
            definition.PackageId,
            definition.Version,
            definition.Name,
            definition.Category,
            definition.Description,
            NormalizeOptional(basePackageId),
            NormalizeOptional(basePackageVersion),
            definition.RequiredDriverIds,
            definition.Products,
            definition.Groups,
            definition.DashboardName,
            definition.DashboardWidgets,
            definition.NextTasks,
            string.Empty);
        return unsigned with { DigestSha256 = ComputeDigest(unsigned) };
    }

    public static (SolutionPackageArtifact Artifact, SolutionPackageKind Kind, SolutionPackageDefinition Definition) Validate(
        SolutionPackageArtifact artifact)
    {
        if (artifact.SchemaVersion != CurrentSchemaVersion)
        {
            throw new DomainRuleException(
                "solution.artifact_schema_unsupported",
                $"仅支持应用模板格式版本 {CurrentSchemaVersion}。");
        }

        if (!Enum.TryParse<SolutionPackageKind>(artifact.Kind, true, out var kind)
            || !Enum.IsDefined(kind))
        {
            throw new DomainRuleException("solution.artifact_kind_invalid", "应用模板类型无效。");
        }

        var definition = artifact.ToDefinition();
        ValidateDefinition(definition);
        ValidateBase(kind, artifact.BasePackageId, artifact.BasePackageVersion);
        var digest = NormalizeDigest(artifact.DigestSha256);
        var actual = ComputeDigest(artifact with { DigestSha256 = string.Empty });
        if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(digest),
                Convert.FromHexString(actual)))
        {
            throw new DomainRuleException(
                "solution.artifact_digest_mismatch",
                "应用模板内容摘要不匹配，文件可能已损坏或被修改。");
        }

        return (artifact with { DigestSha256 = digest }, kind, definition);
    }

    public static void ValidateCustomerOverlay(
        SolutionPackageDefinition baseDefinition,
        SolutionPackageDefinition overlay)
    {
        ValidateDefinition(overlay);
        if (!baseDefinition.RequiredDriverIds.SequenceEqual(overlay.RequiredDriverIds, StringComparer.Ordinal)
            || baseDefinition.Products.Count != overlay.Products.Count
            || baseDefinition.Groups.Count != overlay.Groups.Count
            || baseDefinition.DashboardWidgets.Count != overlay.DashboardWidgets.Count
            || baseDefinition.NextTasks.Count != overlay.NextTasks.Count)
        {
            throw new DomainRuleException(
                "solution.overlay_scope_invalid",
                "客户差异包只能调整名称和说明，不能改变驱动、资源数量或运行结构。");
        }

        for (var index = 0; index < baseDefinition.Products.Count; index++)
        {
            var baseline = baseDefinition.Products[index];
            var value = overlay.Products[index];
            if (baseline.StepId != value.StepId || baseline.TemplateId != value.TemplateId)
            {
                throw new DomainRuleException(
                    "solution.overlay_product_invalid",
                    "客户差异包不能改变产品步骤或底层产品模板。");
            }
        }

        for (var index = 0; index < baseDefinition.Groups.Count; index++)
        {
            if (baseDefinition.Groups[index].StepId != overlay.Groups[index].StepId)
            {
                throw new DomainRuleException(
                    "solution.overlay_group_invalid",
                    "客户差异包不能改变分组步骤。");
            }
        }

        for (var index = 0; index < baseDefinition.DashboardWidgets.Count; index++)
        {
            var baseline = baseDefinition.DashboardWidgets[index];
            var value = overlay.DashboardWidgets[index];
            if (baseline.WidgetId != value.WidgetId
                || baseline.Type != value.Type
                || baseline.X != value.X
                || baseline.Y != value.Y
                || baseline.Width != value.Width
                || baseline.Height != value.Height
                || baseline.Configuration.GetRawText() != value.Configuration.GetRawText())
            {
                throw new DomainRuleException(
                    "solution.overlay_dashboard_invalid",
                    "客户差异包不能改变看板组件类型、位置或技术配置。");
            }
        }

        for (var index = 0; index < baseDefinition.NextTasks.Count; index++)
        {
            var baseline = baseDefinition.NextTasks[index];
            var value = overlay.NextTasks[index];
            if (baseline.TaskId != value.TaskId || baseline.Route != value.Route)
            {
                throw new DomainRuleException(
                    "solution.overlay_task_invalid",
                    "客户差异包不能改变交付任务标识或路由。");
            }
        }
    }

    public static int CompareVersions(string left, string right)
    {
        _ = TryParseVersion(left, out var leftVersion);
        _ = TryParseVersion(right, out var rightVersion);
        return leftVersion.CompareTo(rightVersion);
    }

    public static string ComputeDigest(SolutionPackageArtifact artifact)
    {
        var payload = new
        {
            artifact.SchemaVersion,
            artifact.Kind,
            artifact.PackageId,
            artifact.Version,
            artifact.Name,
            artifact.Category,
            artifact.Description,
            artifact.BasePackageId,
            artifact.BasePackageVersion,
            artifact.RequiredDriverIds,
            artifact.Products,
            artifact.Groups,
            artifact.DashboardName,
            artifact.DashboardWidgets,
            artifact.NextTasks,
        };
        return Convert.ToHexStringLower(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions)));
    }

    public static void ValidateDefinition(SolutionPackageDefinition value)
    {
        ValidateIdentifier(value.PackageId, "solution.package_id_invalid", "模板标识");
        ValidateVersion(value.Version, "solution.package_version_invalid");
        ValidateText(value.Name, 160, "solution.package_name_invalid", "模板名称");
        ValidateText(value.Category, 100, "solution.package_category_invalid", "模板分类");
        ValidateText(value.Description, 1000, "solution.package_description_invalid", "模板说明");
        ValidateText(value.DashboardName, 160, "solution.dashboard_name_invalid", "看板名称");
        ValidateCount(value.RequiredDriverIds, 20, "驱动");
        ValidateCount(value.Products, 50, "产品");
        ValidateCount(value.Groups, 100, "分组");
        ValidateCount(value.DashboardWidgets, 50, "看板组件");
        ValidateCount(value.NextTasks, 50, "交付任务");

        EnsureUnique(value.RequiredDriverIds, item => item, "solution.driver_duplicate", "驱动标识");
        foreach (var driverId in value.RequiredDriverIds)
            ValidateIdentifier(driverId, "solution.driver_id_invalid", "驱动标识", allowDots: true);

        EnsureUnique(value.Products, item => item.StepId, "solution.product_step_duplicate", "产品步骤");
        foreach (var product in value.Products)
        {
            ValidateIdentifier(product.StepId, "solution.product_step_invalid", "产品步骤", allowDots: true);
            ValidateIdentifier(product.TemplateId, "solution.product_template_invalid", "产品模板", allowDots: true);
            ValidateText(product.Name, 160, "solution.product_name_invalid", "产品名称");
            ValidateText(product.Manufacturer, 128, "solution.product_manufacturer_invalid", "厂商名称");
            ValidateText(product.Model, 128, "solution.product_model_invalid", "产品型号");
        }

        EnsureUnique(value.Groups, item => item.StepId, "solution.group_step_duplicate", "分组步骤");
        foreach (var group in value.Groups)
        {
            ValidateIdentifier(group.StepId, "solution.group_step_invalid", "分组步骤", allowDots: true);
            ValidateText(group.Name, 160, "solution.group_name_invalid", "分组名称");
            ValidateText(group.Description, 500, "solution.group_description_invalid", "分组说明");
        }

        EnsureUnique(value.DashboardWidgets, item => item.WidgetId, "solution.widget_duplicate", "组件标识");
        foreach (var widget in value.DashboardWidgets)
        {
            ValidateIdentifier(widget.WidgetId, "solution.widget_id_invalid", "组件标识", allowDots: true);
            ValidateIdentifier(widget.Type, "solution.widget_type_invalid", "组件类型", allowDots: true);
            ValidateText(widget.Title, 160, "solution.widget_title_invalid", "组件标题");
            if (widget.X is < 0 or > 11 || widget.Y is < 0 or > 1000
                || widget.Width is < 1 or > 12 || widget.Height is < 1 or > 20
                || widget.X + widget.Width > 12)
            {
                throw new DomainRuleException("solution.widget_layout_invalid", "看板组件布局超出允许范围。");
            }

            ValidateConfiguration(widget.Configuration);
        }

        EnsureUnique(value.NextTasks, item => item.TaskId, "solution.task_duplicate", "任务标识");
        foreach (var task in value.NextTasks)
        {
            ValidateIdentifier(task.TaskId, "solution.task_id_invalid", "任务标识", allowDots: true);
            ValidateText(task.Title, 160, "solution.task_title_invalid", "任务标题");
            ValidateText(task.Description, 500, "solution.task_description_invalid", "任务说明");
            ValidateIdentifier(task.Route, "solution.task_route_invalid", "任务路由", allowDots: true);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static void ValidateBase(
        SolutionPackageKind kind,
        string? basePackageId,
        string? basePackageVersion)
    {
        if (kind == SolutionPackageKind.Standard)
        {
            if (!string.IsNullOrWhiteSpace(basePackageId) || !string.IsNullOrWhiteSpace(basePackageVersion))
                throw new DomainRuleException("solution.artifact_base_unexpected", "标准模板不能声明基础模板。");
            return;
        }

        ValidateIdentifier(basePackageId ?? string.Empty, "solution.artifact_base_invalid", "基础模板标识");
        ValidateVersion(basePackageVersion ?? string.Empty, "solution.artifact_base_version_invalid");
    }

    private static void ValidateConfiguration(JsonElement configuration)
    {
        if (configuration.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            throw new DomainRuleException("solution.widget_configuration_invalid", "看板组件配置必须是对象。");
        var raw = configuration.ValueKind == JsonValueKind.Null ? "{}" : configuration.GetRawText();
        if (raw.Length > 4096)
            throw new DomainRuleException("solution.widget_configuration_too_large", "单个看板组件配置不能超过 4 KiB。");
        if (SensitiveConfigurationKey().IsMatch(raw))
            throw new DomainRuleException(
                "solution.artifact_sensitive_configuration",
                "应用模板不能包含地址、账号、密码、Token、Secret 或连接字符串。");
    }

    private static void ValidateIdentifier(
        string value,
        string code,
        string label,
        bool allowDots = false)
    {
        var normalized = value?.Trim() ?? string.Empty;
        var pattern = allowDots ? DottedIdentifier() : Identifier();
        if (normalized.Length is < 2 or > 100 || !pattern.IsMatch(normalized))
            throw new DomainRuleException(code, $"{label}必须为 2–100 位小写字母、数字、短横线{(allowDots ? "或点" : string.Empty)}。");
    }

    private static void ValidateVersion(string value, string code)
    {
        if (!TryParseVersion(value, out _))
            throw new DomainRuleException(code, "模板版本必须使用 x.y.z 数字格式。");
    }

    private static bool TryParseVersion(string value, out Version version)
    {
        var normalized = value?.Trim() ?? string.Empty;
        Version? parsed = null;
        var valid = SemanticVersion().IsMatch(normalized)
            && Version.TryParse(normalized, out parsed)
            && parsed is not null;
        version = parsed ?? new Version(0, 0, 0);
        return valid;
    }

    private static void ValidateText(string value, int maximum, string code, string label)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length is < 1 || normalized.Length > maximum)
            throw new DomainRuleException(code, $"{label}长度必须在 1–{maximum} 个字符之间。");
    }

    private static void ValidateCount<T>(IReadOnlyList<T> values, int maximum, string label)
    {
        if (values.Count > maximum)
            throw new DomainRuleException("solution.artifact_count_invalid", $"{label}数量不能超过 {maximum}。");
    }

    private static void EnsureUnique<T>(
        IEnumerable<T> values,
        Func<T, string> selector,
        string code,
        string label)
    {
        if (values.Select(selector).Distinct(StringComparer.Ordinal).Count() != values.Count())
            throw new DomainRuleException(code, $"{label}不能重复。");
    }

    private static string NormalizeDigest(string value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized.Length != 64 || !Digest().IsMatch(normalized))
            throw new DomainRuleException("solution.artifact_digest_invalid", "应用模板摘要必须是 SHA-256 十六进制值。");
        return normalized;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,98}[a-z0-9])?$")]
    private static partial Regex Identifier();

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9.-]{0,98}[a-z0-9])?$")]
    private static partial Regex DottedIdentifier();

    [GeneratedRegex("^(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)\\.(0|[1-9][0-9]*)$")]
    private static partial Regex SemanticVersion();

    [GeneratedRegex("^[a-f0-9]{64}$")]
    private static partial Regex Digest();

    [GeneratedRegex("(?i)\\\"[^\\\"]*(password|secret|token|credential|api[-_]?key|private[-_]?key|connection[-_]?string|host|address|url)[^\\\"]*\\\"\\s*:")]
    private static partial Regex SensitiveConfigurationKey();
}

public sealed class SolutionPackageRegistrationService(
    ISolutionPackageStore store,
    IIdGenerator ids,
    TimeProvider timeProvider)
{
    public ValueTask<IReadOnlyList<SolutionPackageRegistration>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default) => store.ListAsync(tenantId, cancellationToken);

    public ValueTask<SolutionPackageRegistration?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default) =>
        store.FindAsync(tenantId, packageId, packageVersion, cancellationToken);

    public async ValueTask<SolutionPackageRegistration> ImportAsync(
        Guid tenantId,
        SolutionPackageArtifact artifact,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var validated = SolutionPackageArtifacts.Validate(artifact);
        var candidate = new SolutionPackageRegistration(
            ids.NewGuid(),
            tenantId,
            validated.Kind,
            artifact.BasePackageId,
            artifact.BasePackageVersion,
            validated.Definition,
            validated.Artifact.DigestSha256,
            actor.Trim(),
            timeProvider.GetUtcNow());
        var result = await store.GetOrCreateAsync(candidate, cancellationToken);
        if (!string.Equals(result.DigestSha256, candidate.DigestSha256, StringComparison.Ordinal))
        {
            throw new DomainRuleException(
                "solution.package_version_conflict",
                "同一模板版本已存在且内容不同，请提升版本号后再导入。");
        }

        return result;
    }
}
