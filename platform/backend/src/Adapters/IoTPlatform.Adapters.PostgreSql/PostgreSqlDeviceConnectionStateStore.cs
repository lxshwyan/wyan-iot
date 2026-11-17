using IoTPlatform.Modules.Devices;
using Npgsql;
using NpgsqlTypes;
using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlDeviceConnectionStateStore(
    ISqlSugarClient database,
    PostgreSqlOptions options) : IDeviceConnectionStateStore
{
    public async ValueTask<DeviceConnectionState?> FindAsync(
        Guid tenantId,
        Guid deviceId,
        CancellationToken cancellationToken = default)
    {
        var record = await database.Queryable<DeviceConnectionStateRecord>()
            .Where(state => state.TenantId == tenantId && state.DeviceId == deviceId)
            .FirstAsync(cancellationToken);
        return record is null
            ? null
            : new DeviceConnectionState(
                record.TenantId,
                record.DeviceId,
                (DeviceConnectivity)record.Connectivity,
                record.SessionId,
                record.LastSeenAt,
                record.UpdatedAt,
                record.Version);
    }

    public async ValueTask<IReadOnlyList<DeviceConnectionState>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var records = await database.Queryable<DeviceConnectionStateRecord>()
            .Where(state => state.TenantId == tenantId)
            .ToListAsync(cancellationToken);
        return records.Select(record => new DeviceConnectionState(
            record.TenantId,
            record.DeviceId,
            (DeviceConnectivity)record.Connectivity,
            record.SessionId,
            record.LastSeenAt,
            record.UpdatedAt,
            record.Version)).ToArray();
    }

    public async ValueTask UpsertAsync(
        DeviceConnectionState state,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO device_connection_states
                (tenant_id, device_id, connectivity, session_id, last_seen_at, updated_at, version)
            VALUES ($1, $2, $3, $4, $5, $6, $7)
            ON CONFLICT (tenant_id, device_id) DO UPDATE SET
                connectivity = EXCLUDED.connectivity,
                session_id = EXCLUDED.session_id,
                last_seen_at = EXCLUDED.last_seen_at,
                updated_at = EXCLUDED.updated_at,
                version = EXCLUDED.version
            WHERE EXCLUDED.version >= device_connection_states.version
            """,
            connection);
        command.Parameters.AddWithValue(state.TenantId);
        command.Parameters.AddWithValue(state.DeviceId);
        command.Parameters.AddWithValue((short)state.Connectivity);
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Varchar,
            Value = (object?)state.SessionId ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.TimestampTz,
            Value = (object?)state.LastSeenAt ?? DBNull.Value,
        });
        command.Parameters.AddWithValue(state.UpdatedAt);
        command.Parameters.AddWithValue(state.Version);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
