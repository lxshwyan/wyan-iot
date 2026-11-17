using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;
using Npgsql;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlProductTemplateStore(ISqlSugarClient database) : IProductTemplateStore
{
    public async ValueTask AddAsync(TenantProductTemplate template, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.Insertable(ToRecord(template)).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("product.template_duplicate", "同一租户内的产品模板名称不能重复。");
        }
    }

    public async ValueTask UpdateAsync(TenantProductTemplate template, long expectedRevision, CancellationToken cancellationToken = default)
    {
        try
        {
            var affected = await database.Updateable(ToRecord(template))
                .Where(item => item.Id == template.Id && item.TenantId == template.TenantId && item.Revision == expectedRevision)
                .ExecuteCommandAsync(cancellationToken);
            if (affected == 0)
            {
                if (await FindAsync(template.TenantId, template.Id, cancellationToken) is null)
                    throw new ResourceNotFoundException("product.template_not_found", $"产品模板 {template.Id} 不存在。");
                throw new DomainRuleException("product.template_revision_conflict", "模板已被其他请求修改，请刷新后重试。");
            }
        }
        catch (Exception exception) when (PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("product.template_duplicate", "同一租户内的产品模板名称不能重复。");
        }
    }

    public async ValueTask DeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        var affected = await database.Deleteable<ProductTemplateRecord>()
            .Where(item => item.Id == id && item.TenantId == tenantId && item.Revision == expectedRevision)
            .ExecuteCommandAsync(cancellationToken);
        if (affected == 0)
        {
            if (await FindAsync(tenantId, id, cancellationToken) is null)
                throw new ResourceNotFoundException("product.template_not_found", $"产品模板 {id} 不存在。");
            throw new DomainRuleException("product.template_revision_conflict", "模板已被其他请求修改，请刷新后重试。");
        }
    }

    public async ValueTask<TenantProductTemplate?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<ProductTemplateRecord>()
            .Where(item => item.Id == id && item.TenantId == tenantId)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask<IReadOnlyList<TenantProductTemplate>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<ProductTemplateRecord>()
            .Where(item => item.TenantId == tenantId)
            .OrderByDescending(item => item.UpdatedAt)
            .OrderBy(item => item.Name)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    private static ProductTemplateRecord ToRecord(TenantProductTemplate template) => new()
    {
        Id = template.Id,
        TenantId = template.TenantId,
        Name = template.Name,
        Category = template.Category,
        Description = template.Description,
        DriverId = template.DriverId,
        DriverVersionRange = template.DriverVersionRange,
        TransportConfigSchema = template.TransportConfigSchema,
        DeviceConfigSchema = template.DeviceConfigSchema,
        PropertiesJson = ProfileDefinitionSerializer.Serialize(template.Properties),
        FunctionsJson = ProfileDefinitionSerializer.Serialize(template.Functions),
        EventsJson = ProfileDefinitionSerializer.Serialize(template.Events),
        WidgetHints = template.WidgetHints,
        PlatformContractRange = template.PlatformContractRange,
        Revision = template.Revision,
        CreatedAt = template.CreatedAt,
        UpdatedAt = template.UpdatedAt,
    };

    private static TenantProductTemplate ToDomain(ProductTemplateRecord record) => new(
        record.Id,
        record.TenantId,
        record.Name,
        record.Category,
        record.Description,
        record.DriverId,
        record.DriverVersionRange,
        record.TransportConfigSchema,
        record.DeviceConfigSchema,
        ProfileDefinitionSerializer.Deserialize<PointDefinition>(record.PropertiesJson),
        ProfileDefinitionSerializer.Deserialize<FunctionDefinition>(record.FunctionsJson),
        ProfileDefinitionSerializer.Deserialize<EventDefinition>(record.EventsJson),
        record.WidgetHints,
        record.PlatformContractRange,
        record.Revision,
        record.CreatedAt,
        record.UpdatedAt);
}
