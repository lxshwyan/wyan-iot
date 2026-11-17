using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Devices;
using Npgsql;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlDeviceCredentialStore(ISqlSugarClient database) : IDeviceCredentialStore
{
    public async ValueTask AddAsync(
        DeviceCredential credential,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await database.Insertable(ToRecord(credential)).ExecuteCommandAsync(cancellationToken);
        }
        catch (Exception exception) when (
            PostgreSqlExceptionMapper.FindPostgresException(exception)?.SqlState
                == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException(
                "device.credential_key_duplicate",
                "同一设备不能存在相同 Key ID 的有效凭证。");
        }
    }

    public async ValueTask UpdateAsync(
        DeviceCredential credential,
        CancellationToken cancellationToken = default) =>
        _ = await database.Updateable(ToRecord(credential))
            .Where(existing =>
                existing.Id == credential.Id && existing.TenantId == credential.TenantId)
            .ExecuteCommandAsync(cancellationToken);

    public async ValueTask<DeviceCredential?> FindAsync(
        Guid tenantId,
        Guid credentialId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<DeviceCredentialRecord>()
            .Where(item => item.TenantId == tenantId && item.Id == credentialId)
            .FirstAsync(cancellationToken);
        return record is null ? null : ToDomain(record);
    }

    public async ValueTask<IReadOnlyList<DeviceCredential>> ListAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<DeviceCredentialRecord>()
            .Where(item => item.TenantId == tenantId && item.DeviceId == deviceId)
            .OrderByDescending(item => item.CreatedAt)
            .ToListAsync(cancellationToken);
        return records.Select(ToDomain).ToArray();
    }

    private static DeviceCredentialRecord ToRecord(DeviceCredential credential) =>
        new()
        {
            Id = credential.Id,
            TenantId = credential.TenantId,
            DeviceId = credential.DeviceId,
            Type = (short)credential.Type,
            KeyId = credential.KeyId,
            SecretHash = credential.SecretHash,
            Fingerprint = credential.Fingerprint,
            Status = (short)credential.Status,
            ExpiresAt = credential.ExpiresAt,
            RevokedAt = credential.RevokedAt,
            CreatedAt = credential.CreatedAt,
        };

    private static DeviceCredential ToDomain(DeviceCredentialRecord record) =>
        new(
            record.Id,
            record.TenantId,
            record.DeviceId,
            (DeviceCredentialType)record.Type,
            record.KeyId,
            record.SecretHash,
            record.Fingerprint,
            (DeviceCredentialStatus)record.Status,
            record.ExpiresAt,
            record.RevokedAt,
            record.CreatedAt);
}
