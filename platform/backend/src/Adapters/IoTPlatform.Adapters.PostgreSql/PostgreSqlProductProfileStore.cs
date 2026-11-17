using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Products;
using Npgsql;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlProductProfileStore(ISqlSugarClient database) : IProductProfileStore
{
    public async ValueTask AddAsync(
        ProductProfile profile,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await database.Insertable(ToRecord(profile)).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (
            PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState
                == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException(
                "product.profile_duplicate",
                "同一租户内相同厂商、型号和版本的产品 Profile 已存在。");
        }
    }

    public async ValueTask<ProductProfile?> FindAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<ProductProfileRecord>()
            .Where(profile => profile.TenantId == tenantId && profile.Id == id)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask UpdateAsync(
        ProductProfile profile,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        int affected;
        try
        {
            affected = await database.Updateable(ToRecord(profile))
            .Where(existing =>
                existing.Id == profile.Id
                && existing.TenantId == profile.TenantId
                && existing.Revision == expectedRevision)
                .ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("product.profile_duplicate", "同一租户内相同厂商、型号和版本的产品已存在。");
        }
        if (affected == 0)
        {
            if (await FindAsync(profile.TenantId, profile.Id, cancellationToken) is null)
            {
                throw new ResourceNotFoundException("product.not_found", $"产品 {profile.Id} 不存在。");
            }

            throw new DomainRuleException(
                "product.revision_conflict",
                "Profile 已被其他请求修改，请刷新后重试。");
        }
    }

    public async ValueTask<IReadOnlyList<ProductProfile>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<ProductProfileRecord>()
            .Where(profile => profile.TenantId == tenantId)
            .OrderBy(profile => profile.Name)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask<IReadOnlyList<ProductProfile>> ListPageAsync(Guid tenantId, int offset, int limit, CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<ProductProfileRecord>().Where(profile => profile.TenantId == tenantId)
            .OrderBy(profile => profile.Name).OrderBy(profile => profile.Id).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask<IReadOnlyList<ProductProfile>> ListVersionsAsync(
        Guid tenantId,
        Guid profileKey,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<ProductProfileRecord>()
            .Where(profile => profile.TenantId == tenantId && profile.ProfileKey == profileKey)
            .OrderBy(profile => profile.Version)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    private static ProductProfileRecord ToRecord(ProductProfile profile) =>
        new()
        {
            Id = profile.Id,
            ProfileKey = profile.ProfileKey,
            TenantId = profile.TenantId,
            Name = profile.Name,
            Manufacturer = profile.Manufacturer,
            Model = profile.Model,
            Version = profile.Version,
            Published = profile.Published,
            Status = (short)profile.Status,
            DriverId = profile.DriverId,
            DriverVersionRange = profile.DriverVersionRange,
            TransportConfigSchema = profile.TransportConfigSchema,
            DeviceConfigSchema = profile.DeviceConfigSchema,
            PropertiesJson = ProfileDefinitionSerializer.Serialize(profile.Properties),
            FunctionsJson = ProfileDefinitionSerializer.Serialize(profile.Functions),
            EventsJson = ProfileDefinitionSerializer.Serialize(profile.Events),
            WidgetHints = profile.WidgetHints,
            PlatformContractRange = profile.PlatformContractRange,
            Checksum = profile.Checksum,
            PublishedAt = profile.PublishedAt,
            Revision = profile.Revision,
            CreatedAt = profile.CreatedAt,
        };

    private static ProductProfile ToDomain(ProductProfileRecord record) =>
        new(
            record.Id,
            record.ProfileKey,
            record.TenantId,
            record.Name,
            record.Manufacturer,
            record.Model,
            record.Version,
            (ProfileStatus)record.Status,
            record.DriverId,
            record.DriverVersionRange,
            record.TransportConfigSchema,
            record.DeviceConfigSchema,
            ProfileDefinitionSerializer.Deserialize<PointDefinition>(record.PropertiesJson),
            ProfileDefinitionSerializer.Deserialize<FunctionDefinition>(record.FunctionsJson),
            ProfileDefinitionSerializer.Deserialize<EventDefinition>(record.EventsJson),
            record.WidgetHints,
            record.PlatformContractRange,
            record.Checksum,
            record.PublishedAt,
            record.Revision,
            record.CreatedAt);
}
