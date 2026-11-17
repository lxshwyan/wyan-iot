using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;

namespace IoTPlatform.Modules.Products;

public sealed record TenantProductTemplate(
    Guid Id,
    Guid TenantId,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string? WidgetHints,
    string PlatformContractRange,
    long Revision,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string TemplateId => $"custom-{Id:N}";

    public static TenantProductTemplate Create(
        Guid id,
        Guid tenantId,
        string name,
        string category,
        string description,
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
        if (id == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new DomainRuleException("product.template_identifier_required", "模板和租户标识不能为空。");
        }

        return new TenantProductTemplate(
            id,
            tenantId,
            NormalizeName(name),
            NormalizeText(category, "product.template_category_required", "模板分类不能为空。", 128),
            NormalizeText(description, "product.template_description_required", "模板说明不能为空。", 1000),
            ProductProfile.NormalizeRequired(driverId, "product.driver_required", "驱动标识不能为空。"),
            ProductProfile.NormalizeRequired(driverVersionRange, "product.driver_range_required", "驱动版本范围不能为空。"),
            ProductProfile.NormalizeJsonObject(transportConfigSchema, "product.transport_schema_invalid"),
            ProductProfile.NormalizeJsonObject(deviceConfigSchema, "product.device_schema_invalid"),
            ProductProfile.Copy(properties),
            ProductProfile.Copy(functions),
            ProductProfile.Copy(events),
            ProductProfile.NormalizeOptionalJsonObject(widgetHints, "product.widget_hints_invalid"),
            ProductProfile.NormalizeRequired(platformContractRange, "product.platform_contract_required", "平台契约范围不能为空。"),
            Revision: 1,
            createdAt,
            UpdatedAt: createdAt);
    }

    public TenantProductTemplate Replace(
        string name,
        string category,
        string description,
        string driverId,
        string driverVersionRange,
        string transportConfigSchema,
        string deviceConfigSchema,
        IReadOnlyList<PointDefinition> properties,
        IReadOnlyList<FunctionDefinition> functions,
        IReadOnlyList<EventDefinition> events,
        string? widgetHints,
        string platformContractRange,
        DateTimeOffset updatedAt) =>
        this with
        {
            Name = NormalizeName(name),
            Category = NormalizeText(category, "product.template_category_required", "模板分类不能为空。", 128),
            Description = NormalizeText(description, "product.template_description_required", "模板说明不能为空。", 1000),
            DriverId = ProductProfile.NormalizeRequired(driverId, "product.driver_required", "驱动标识不能为空。"),
            DriverVersionRange = ProductProfile.NormalizeRequired(driverVersionRange, "product.driver_range_required", "驱动版本范围不能为空。"),
            TransportConfigSchema = ProductProfile.NormalizeJsonObject(transportConfigSchema, "product.transport_schema_invalid"),
            DeviceConfigSchema = ProductProfile.NormalizeJsonObject(deviceConfigSchema, "product.device_schema_invalid"),
            Properties = ProductProfile.Copy(properties),
            Functions = ProductProfile.Copy(functions),
            Events = ProductProfile.Copy(events),
            WidgetHints = ProductProfile.NormalizeOptionalJsonObject(widgetHints, "product.widget_hints_invalid"),
            PlatformContractRange = ProductProfile.NormalizeRequired(platformContractRange, "product.platform_contract_required", "平台契约范围不能为空。"),
            Revision = Revision + 1,
            UpdatedAt = updatedAt,
        };

    public ProductProfileTemplate ToProfileTemplate() =>
        new(
            TemplateId,
            Name,
            Category,
            Description,
            DriverId,
            DriverVersionRange,
            TransportConfigSchema,
            DeviceConfigSchema,
            Properties,
            Functions,
            Events,
            WidgetHints,
            PlatformContractRange);

    private static string NormalizeName(string value) =>
        NormalizeText(value, "product.template_name_required", "模板名称不能为空。", 128);

    private static string NormalizeText(string value, string code, string message, int maximumLength)
    {
        var normalized = value?.Trim() ?? string.Empty;
        if (normalized.Length == 0)
        {
            throw new DomainRuleException(code, message);
        }

        if (normalized.Length > maximumLength)
        {
            throw new DomainRuleException("product.template_value_too_long", $"模板文本字段不能超过 {maximumLength} 个字符。");
        }

        return normalized;
    }
}

public sealed record CreateProductTemplateCommand(
    Guid TenantId,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string? WidgetHints,
    string PlatformContractRange);

public sealed record ReplaceProductTemplateCommand(
    Guid TenantId,
    Guid Id,
    long ExpectedRevision,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string? WidgetHints,
    string PlatformContractRange);

public interface IProductTemplateStore
{
    ValueTask AddAsync(TenantProductTemplate template, CancellationToken cancellationToken = default);
    ValueTask UpdateAsync(TenantProductTemplate template, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask DeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default);
    ValueTask<TenantProductTemplate?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<TenantProductTemplate>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default);
}

public sealed class ProductTemplateService(
    IProductTemplateStore store,
    IIdGenerator idGenerator,
    TimeProvider timeProvider)
{
    public ValueTask<IReadOnlyList<TenantProductTemplate>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        store.ListAsync(tenantId, cancellationToken);

    public async ValueTask<TenantProductTemplate> GetRequiredAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        await store.FindAsync(tenantId, id, cancellationToken)
        ?? throw new ResourceNotFoundException("product.template_not_found", $"产品模板 {id} 不存在。");

    public async ValueTask<TenantProductTemplate> CreateAsync(CreateProductTemplateCommand command, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var template = TenantProductTemplate.Create(
            idGenerator.NewGuid(), command.TenantId, command.Name, command.Category, command.Description,
            command.DriverId, command.DriverVersionRange, command.TransportConfigSchema, command.DeviceConfigSchema,
            command.Properties, command.Functions, command.Events,
            command.WidgetHints, command.PlatformContractRange, now);
        await store.AddAsync(template, cancellationToken);
        return template;
    }

    public async ValueTask<TenantProductTemplate> ReplaceAsync(ReplaceProductTemplateCommand command, CancellationToken cancellationToken = default)
    {
        var existing = await GetRequiredAsync(command.TenantId, command.Id, cancellationToken);
        EnsureRevision(existing, command.ExpectedRevision);
        var updated = existing.Replace(
            command.Name, command.Category, command.Description, command.DriverId, command.DriverVersionRange,
            command.TransportConfigSchema, command.DeviceConfigSchema, command.Properties, command.Functions,
            command.Events, command.WidgetHints, command.PlatformContractRange, timeProvider.GetUtcNow());
        await store.UpdateAsync(updated, command.ExpectedRevision, cancellationToken);
        return updated;
    }

    public async ValueTask DeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        var existing = await GetRequiredAsync(tenantId, id, cancellationToken);
        EnsureRevision(existing, expectedRevision);
        await store.DeleteAsync(tenantId, id, expectedRevision, cancellationToken);
    }

    private static void EnsureRevision(TenantProductTemplate template, long expectedRevision)
    {
        if (template.Revision != expectedRevision)
        {
            throw new DomainRuleException("product.template_revision_conflict", "模板已被其他请求修改，请刷新后重试。");
        }
    }
}
