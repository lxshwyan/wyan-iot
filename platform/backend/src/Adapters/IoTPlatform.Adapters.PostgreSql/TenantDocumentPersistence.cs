using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

internal enum TenantDocumentKind { DeviceLocation, MapSettings, Visualization }

internal sealed class TenantDocumentPersistence(PostgreSqlOptions options, TenantDocumentKind kind)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly (string Table, string Key) _spec = kind switch
    {
        TenantDocumentKind.DeviceLocation => ("device_locations", "device_id"),
        TenantDocumentKind.MapSettings => ("tenant_map_settings", "tenant_id"),
        TenantDocumentKind.Visualization => ("visualization_dashboards", "id"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public async ValueTask<IReadOnlyList<T>> ListAsync<T>(Guid tenantId, Guid? after, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT document::text FROM {_spec.Table} WHERE tenant_id=$1 AND ($2::uuid IS NULL OR {_spec.Key}>$2) ORDER BY {_spec.Key} LIMIT $3;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)after ?? DBNull.Value });
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<T>();
        while (await reader.ReadAsync(cancellationToken)) items.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), JsonOptions)!);
        return items;
    }

    public async ValueTask<T?> FindAsync<T>(Guid tenantId, Guid id, CancellationToken cancellationToken) where T : class
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT document::text FROM {_spec.Table} WHERE tenant_id=$1 AND {_spec.Key}=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string json ? JsonSerializer.Deserialize<T>(json, JsonOptions) : null;
    }

    public async ValueTask<bool> TrySaveAsync<T>(Guid tenantId, Guid id, T value, long revision, long expectedRevision, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var insert = _spec.Key == "tenant_id"
            ? $"INSERT INTO {_spec.Table}(tenant_id,document,revision) SELECT $1,$3,$4 WHERE $1=$2 ON CONFLICT DO NOTHING;"
            : $"INSERT INTO {_spec.Table}(tenant_id,{_spec.Key},document,revision) VALUES($1,$2,$3,$4) ON CONFLICT DO NOTHING;";
        var sql = expectedRevision == 0 ? insert : $"UPDATE {_spec.Table} SET document=$3,revision=$4 WHERE tenant_id=$1 AND {_spec.Key}=$2 AND revision=$5;";
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(value, JsonOptions) });
        command.Parameters.AddWithValue(revision);
        if (expectedRevision != 0) command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<bool> TryDeleteAsync(Guid tenantId, Guid id, long expectedRevision, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"DELETE FROM {_spec.Table} WHERE tenant_id=$1 AND {_spec.Key}=$2 AND revision=$3;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
