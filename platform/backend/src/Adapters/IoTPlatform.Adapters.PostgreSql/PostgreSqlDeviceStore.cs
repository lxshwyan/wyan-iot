using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.Modules.Devices;
using Npgsql;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlDeviceStore(ISqlSugarClient database) : IDeviceStore
{
    public async ValueTask<Device?> FindByExternalIdAsync(Guid tenantId, string externalId, CancellationToken cancellationToken = default)
    {
        var normalized = externalId.ToLowerInvariant();
        var record = await database.Queryable<DeviceRecord>().Where(device => device.TenantId == tenantId && device.ExternalId.ToLower() == normalized).FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask AddAsync(Device device, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await database.Insertable(ToRecord(device)).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (IsUniqueViolation(exception))
        {
            throw new DomainRuleException(
                "device.external_id_duplicate",
                "同一租户内设备外部标识必须唯一。");
        }
        catch (Exception exception) when (IsForeignKeyViolation(exception, "fk_devices_parent"))
        {
            throw new DomainRuleException("device.parent_not_found", "父设备不存在或不属于当前租户。");
        }
        catch (Exception exception) when (IsForeignKeyViolation(exception, "fk_devices_product"))
        {
            throw new DomainRuleException("device.product_not_found", "产品不存在或不属于当前租户。");
        }
        catch (Exception exception) when (IsProfileNotPublished(exception))
        {
            throw new DomainRuleException(
                "device.profile_not_published",
                "设备只能绑定当前已发布、未废弃的 ProfileVersion。");
        }
    }

    public async ValueTask<Device?> FindAsync(
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<DeviceRecord>()
            .Where(device => device.TenantId == tenantId && device.Id == id)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask UpdateAsync(
        Device device,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var affected = await database.Updateable(ToRecord(device))
                .Where(existing =>
                    existing.Id == device.Id
                    && existing.TenantId == device.TenantId
                    && existing.Revision == expectedRevision)
                .ExecuteCommandAsync(cancellationToken);
            if (affected == 0)
            {
                if (await FindAsync(device.TenantId, device.Id, cancellationToken) is null)
                {
                    throw new ResourceNotFoundException("device.not_found", $"设备 {device.Id} 不存在。");
                }

                throw new DomainRuleException(
                    "device.revision_conflict",
                    "设备已被其他请求修改，请刷新后重试。");
            }
        }
        catch (Exception exception) when (IsForeignKeyViolation(exception, "fk_devices_product"))
        {
            throw new DomainRuleException("device.product_not_found", "产品不存在或不属于当前租户。");
        }
        catch (Exception exception) when (IsProfileNotPublished(exception))
        {
            throw new DomainRuleException(
                "device.profile_not_published",
                "设备只能绑定当前已发布、未废弃的 ProfileVersion。");
        }
    }

    public async ValueTask<IReadOnlyList<Device>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<DeviceRecord>()
            .Where(device => device.TenantId == tenantId)
            .OrderBy(device => device.Name)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask<IReadOnlyList<Device>> ListPageAsync(Guid tenantId, int offset, int limit, CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<DeviceRecord>().Where(device => device.TenantId == tenantId)
            .OrderBy(device => device.Name).OrderBy(device => device.Id).Skip(offset).Take(limit).ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask<IReadOnlyList<Device>> ListChildrenAsync(
        Guid tenantId,
        Guid parentDeviceId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<DeviceRecord>()
            .Where(device =>
                device.TenantId == tenantId && device.ParentDeviceId == parentDeviceId)
            .OrderBy(device => device.Name)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    public async ValueTask<DeviceSearchPage> SearchAsync(Guid tenantId, DeviceListFilter filter, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var keyword = filter.Search?.ToLowerInvariant() ?? string.Empty;
        var included = filter.DeviceIds?.ToArray() ?? [];
        var excluded = filter.ExcludedDeviceIds?.ToArray() ?? [];
        var query = database.Queryable<DeviceRecord>().Where(device => device.TenantId == tenantId)
            .WhereIF(keyword.Length > 0, device => device.Name.ToLower().Contains(keyword) || device.ExternalId.ToLower().Contains(keyword))
            .WhereIF(filter.ProductProfileId is not null, device => device.ProductProfileId == filter.ProductProfileId)
            .WhereIF(filter.Kind is not null, device => device.Kind == (short)filter.Kind!.Value)
            .WhereIF(filter.LifecycleStatus is not null, device => device.LifecycleStatus == (short)filter.LifecycleStatus!.Value)
            .WhereIF(filter.DeviceIds is not null, device => included.Contains(device.Id))
            .WhereIF(excluded.Length > 0, device => !excluded.Contains(device.Id));
        var total = await query.CountAsync(cancellationToken);
        var current = Math.Min(page, Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)));
        var records = await query.OrderBy(device => device.Name).OrderBy(device => device.Id)
            .Skip((current - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new DeviceSearchPage(records.Select(ToDomain).ToArray(), total, current, pageSize);
    }

    private static bool IsUniqueViolation(Exception exception) =>
        PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState
            == PostgresErrorCodes.UniqueViolation;

    private static bool IsForeignKeyViolation(Exception exception, string constraintName)
    {
        var postgresException = PostgreSqlExceptionMapper.FindPostgresException(exception);
        return postgresException?.SqlState == PostgresErrorCodes.ForeignKeyViolation
            && string.Equals(postgresException.ConstraintName, constraintName, StringComparison.Ordinal);
    }

    private static bool IsProfileNotPublished(Exception exception)
    {
        var postgresException = PostgreSqlExceptionMapper.FindPostgresException(exception);
        return postgresException?.SqlState == PostgresErrorCodes.CheckViolation
            && string.Equals(
                postgresException.ConstraintName,
                "ck_devices_profile_published",
                StringComparison.Ordinal);
    }

    private static DeviceRecord ToRecord(Device device) =>
        new()
        {
            Id = device.Id,
            TenantId = device.TenantId,
            ProductProfileId = device.ProductProfileId,
            ParentDeviceId = device.ParentDeviceId,
            Name = device.Name,
            ExternalId = device.ExternalId,
            Kind = (short)device.Kind,
            LifecycleStatus = (short)device.LifecycleStatus,
            ConnectionMode = (short)device.ConnectionMode,
            TransportConfig = device.TransportConfig,
            DeviceConfig = device.DeviceConfig,
            Revision = device.Revision,
            ActivatedAt = device.ActivatedAt,
            DecommissionedAt = device.DecommissionedAt,
            CreatedAt = device.CreatedAt,
        };

    private static Device ToDomain(DeviceRecord record) =>
        new(
            record.Id,
            record.TenantId,
            record.ProductProfileId,
            record.ParentDeviceId,
            record.Name,
            record.ExternalId,
            (DeviceKind)record.Kind,
            (DeviceLifecycleStatus)record.LifecycleStatus,
            record.TransportConfig,
            record.DeviceConfig,
            record.Revision,
            record.ActivatedAt,
            record.DecommissionedAt,
            record.CreatedAt,
            (DeviceConnectionMode)record.ConnectionMode);
}
