using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public enum ProfileStatus
{
    Draft = 1,
    Validating = 2,
    Published = 3,
    Deprecated = 4,
}

public sealed record ProductProfile(
    Guid Id,
    Guid ProfileKey,
    Guid TenantId,
    string Name,
    string Manufacturer,
    string Model,
    int Version,
    ProfileStatus Status,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string? WidgetHints,
    string PlatformContractRange,
    string? Checksum,
    DateTimeOffset? PublishedAt,
    long Revision,
    DateTimeOffset CreatedAt)
{
    public bool Published => Status is ProfileStatus.Published or ProfileStatus.Deprecated;

    public static ProductProfile Create(
        Guid id,
        Guid tenantId,
        string name,
        string manufacturer,
        string model,
        DateTimeOffset createdAt) =>
        CreateDraft(
            id,
            id,
            tenantId,
            name,
            manufacturer,
            model,
            version: 1,
            driverId: "unassigned",
            driverVersionRange: "*",
            transportConfigSchema: "{}",
            deviceConfigSchema: "{}",
            properties: [],
            functions: [],
            events: [],
            widgetHints: null,
            platformContractRange: "1.x",
            createdAt);

    public static ProductProfile CreateDraft(
        Guid id,
        Guid profileKey,
        Guid tenantId,
        string name,
        string manufacturer,
        string model,
        int version,
        string driverId,
        string driverVersionRange,
        string transportConfigSchema,
        string deviceConfigSchema,
        IReadOnlyList<PointDefinition> properties,
        IReadOnlyList<FunctionDefinition> functions,
        IReadOnlyList<EventDefinition> events,
        string? widgetHints,
        string platformContractRange,
        DateTimeOffset createdAt)
    {
        if (id == Guid.Empty || profileKey == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new DomainRuleException("product.identifier_required", "产品、Profile 和租户标识不能为空。");
        }

        if (version <= 0)
        {
            throw new DomainRuleException("product.version_invalid", "Profile 版本必须大于零。");
        }

        return new ProductProfile(
            id,
            profileKey,
            tenantId,
            NormalizeRequired(name, "product.name_required", "产品名称不能为空。"),
            NormalizeRequired(manufacturer, "product.manufacturer_required", "厂商不能为空。"),
            NormalizeRequired(model, "product.model_required", "型号不能为空。"),
            version,
            ProfileStatus.Draft,
            NormalizeRequired(driverId, "product.driver_required", "驱动标识不能为空。"),
            NormalizeRequired(driverVersionRange, "product.driver_range_required", "驱动版本范围不能为空。"),
            NormalizeJsonObject(transportConfigSchema, "product.transport_schema_invalid"),
            NormalizeJsonObject(deviceConfigSchema, "product.device_schema_invalid"),
            Copy(properties),
            Copy(functions),
            Copy(events),
            NormalizeOptionalJsonObject(widgetHints, "product.widget_hints_invalid"),
            NormalizeRequired(
                platformContractRange,
                "product.platform_contract_required",
                "平台契约范围不能为空。"),
            Checksum: null,
            PublishedAt: null,
            Revision: 1,
            createdAt);
    }

    public ProductProfile ReplaceDraftDefinition(
        string name,
        string driverId,
        string driverVersionRange,
        string transportConfigSchema,
        string deviceConfigSchema,
        IReadOnlyList<PointDefinition> properties,
        IReadOnlyList<FunctionDefinition> functions,
        IReadOnlyList<EventDefinition> events,
        string? widgetHints,
        string platformContractRange,
        string? manufacturer = null,
        string? model = null)
    {
        EnsureDraft();
        return this with
        {
            Manufacturer = manufacturer is null ? Manufacturer : NormalizeRequired(manufacturer, "product.manufacturer_required", "厂商不能为空。"),
            Model = model is null ? Model : NormalizeRequired(model, "product.model_required", "型号不能为空。"),
            Name = NormalizeRequired(name, "product.name_required", "产品名称不能为空。"),
            DriverId = NormalizeRequired(driverId, "product.driver_required", "驱动标识不能为空。"),
            DriverVersionRange = NormalizeRequired(
                driverVersionRange,
                "product.driver_range_required",
                "驱动版本范围不能为空。"),
            TransportConfigSchema = NormalizeJsonObject(
                transportConfigSchema,
                "product.transport_schema_invalid"),
            DeviceConfigSchema = NormalizeJsonObject(deviceConfigSchema, "product.device_schema_invalid"),
            Properties = Copy(properties),
            Functions = Copy(functions),
            Events = Copy(events),
            WidgetHints = NormalizeOptionalJsonObject(widgetHints, "product.widget_hints_invalid"),
            PlatformContractRange = NormalizeRequired(
                platformContractRange,
                "product.platform_contract_required",
                "平台契约范围不能为空。"),
            Revision = Revision + 1,
        };
    }

    public ProductProfile Publish(DateTimeOffset publishedAt)
    {
        EnsureDraft();
        ProfileDefinitionValidator.Validate(this);
        var validating = this with { Status = ProfileStatus.Validating };
        return validating with
        {
            Status = ProfileStatus.Published,
            Checksum = ProfileChecksum.Compute(validating),
            PublishedAt = publishedAt,
            Revision = Revision + 1,
        };
    }

    public ProductProfile CreateNextVersion(Guid id, DateTimeOffset createdAt)
    {
        if (!Published)
        {
            throw new DomainRuleException(
                "product.version_source_not_published",
                "只能从已发布版本创建下一草稿版本。");
        }

        return CreateDraft(
            id,
            ProfileKey,
            TenantId,
            Name,
            Manufacturer,
            Model,
            Version + 1,
            DriverId,
            DriverVersionRange,
            TransportConfigSchema,
            DeviceConfigSchema,
            Properties,
            Functions,
            Events,
            WidgetHints,
            PlatformContractRange,
            createdAt);
    }

    public ProductProfile Deprecate()
    {
        if (Status != ProfileStatus.Published)
        {
            throw new DomainRuleException(
                "product.profile_not_published",
                "只有已发布的 Profile 可以废弃。");
        }

        return this with { Status = ProfileStatus.Deprecated, Revision = Revision + 1 };
    }

    private void EnsureDraft()
    {
        if (Status != ProfileStatus.Draft)
        {
            throw new DomainRuleException(
                "product.published_immutable",
                "已发布或废弃的 ProfileVersion 不可修改，请创建新版本。");
        }
    }

    internal static IReadOnlyList<T> Copy<T>(IReadOnlyList<T>? values) =>
        values?.ToArray() ?? [];

    internal static string NormalizeRequired(string value, string code, string message)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            throw new DomainRuleException(code, message);
        }

        if (normalized.Length > 128)
        {
            throw new DomainRuleException("product.value_too_long", "产品文本字段不能超过 128 个字符。");
        }

        return normalized;
    }

    internal static string NormalizeJsonObject(string value, string code)
    {
        if (Encoding.UTF8.GetByteCount(value) > 256 * 1024)
        {
            throw new DomainRuleException(code, "JSON Schema 不能超过 256 KiB。");
        }

        try
        {
            using var document = JsonDocument.Parse(value);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException();
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            throw new DomainRuleException(code, "必须提供有效的 JSON 对象。");
        }
    }

    internal static string? NormalizeOptionalJsonObject(string? value, string code) =>
        string.IsNullOrWhiteSpace(value) ? null : NormalizeJsonObject(value, code);
}

internal static class ProfileDefinitionValidator
{
    public static void Validate(ProductProfile profile)
    {
        EnsureUnique(profile.Properties.Select(point => point.PointId), "product.property_duplicate");
        EnsureUnique(profile.Events.Select(item => item.EventType), "product.event_duplicate");
        EnsureUnique(profile.Functions.Select(item => item.FunctionId), "product.function_duplicate");

        ProfileSchemaValidator.ValidateSchema(profile.TransportConfigSchema);
        ProfileSchemaValidator.ValidateSchema(profile.DeviceConfigSchema);
        foreach (var item in profile.Events)
        {
            ProfileSchemaValidator.ValidateSchema(item.PayloadSchema);
        }

        foreach (var item in profile.Functions)
        {
            ProfileSchemaValidator.ValidateSchema(item.InputSchema);
        }

        if (profile.DriverId == "unassigned")
        {
            throw new DomainRuleException(
                "product.driver_unassigned",
                "发布前必须选择驱动。");
        }
    }

    private static void EnsureUnique(IEnumerable<string> values, string code)
    {
        var identifiers = values.ToArray();
        if (identifiers.Distinct(StringComparer.Ordinal).Count() != identifiers.Length)
        {
            throw new DomainRuleException(code, "已发布能力中的稳定标识不能重复。");
        }
    }
}

internal static class ProfileChecksum
{
    public static string Compute(ProductProfile profile)
    {
        var canonical = JsonSerializer.Serialize(new
        {
            profile.ProfileKey,
            profile.TenantId,
            profile.Name,
            profile.Manufacturer,
            profile.Model,
            profile.Version,
            profile.DriverId,
            profile.DriverVersionRange,
            profile.TransportConfigSchema,
            profile.DeviceConfigSchema,
            profile.Properties,
            profile.Functions,
            profile.Events,
            profile.WidgetHints,
            profile.PlatformContractRange,
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }
}
