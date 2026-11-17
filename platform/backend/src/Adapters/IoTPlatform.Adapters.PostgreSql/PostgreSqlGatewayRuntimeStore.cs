using System.Text.Json;
using IoTPlatform.Modules.DriverRuntime;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlGatewayRuntimeStore(PostgreSqlOptions options) : IGatewayRuntimeStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask UpsertAsync(
        GatewayRuntimeReport report,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO gateway_runtime_reports
                (gateway_id, started_at, heartbeat_at, manifests, instances, host_metrics, driver_updates_enabled, driver_update_tenant_ids, edge_buffer, messaging_enabled)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)
            ON CONFLICT (gateway_id) DO UPDATE SET
                started_at=EXCLUDED.started_at,
                heartbeat_at=EXCLUDED.heartbeat_at,
                manifests=EXCLUDED.manifests,
                instances=EXCLUDED.instances,
                host_metrics=EXCLUDED.host_metrics,
                driver_updates_enabled=EXCLUDED.driver_updates_enabled,
                driver_update_tenant_ids=EXCLUDED.driver_update_tenant_ids,
                edge_buffer=EXCLUDED.edge_buffer, messaging_enabled=EXCLUDED.messaging_enabled;
            """,
            connection)
        {
            CommandTimeout = options.CommandTimeoutSeconds,
        };
        command.Parameters.AddWithValue(report.GatewayId);
        command.Parameters.AddWithValue(report.StartedAt);
        command.Parameters.AddWithValue(report.HeartbeatAt);
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = JsonSerializer.Serialize(report.Manifests, JsonOptions),
        });
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = JsonSerializer.Serialize(report.Instances, JsonOptions),
        });
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = report.Host is null ? DBNull.Value : JsonSerializer.Serialize(report.Host, JsonOptions),
        });
        command.Parameters.AddWithValue(report.DriverUpdatesEnabled);
        command.Parameters.AddWithValue(report.DriverUpdateTenantIds?.ToArray() ?? Array.Empty<Guid>());
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = report.Edge is null ? DBNull.Value : JsonSerializer.Serialize(report.Edge, JsonOptions)
        });
        command.Parameters.AddWithValue(report.MessagingEnabled);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<GatewayRuntimeReport>> ListActiveAsync(
        DateTimeOffset heartbeatSince,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT gateway_id,started_at,heartbeat_at,manifests::text,instances::text,host_metrics::text,driver_updates_enabled,driver_update_tenant_ids,edge_buffer::text,messaging_enabled
            FROM gateway_runtime_reports
            WHERE heartbeat_at >= $1
            ORDER BY gateway_id;
            """,
            connection)
        {
            CommandTimeout = options.CommandTimeoutSeconds,
        };
        command.Parameters.AddWithValue(heartbeatSince);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var reports = new List<GatewayRuntimeReport>();
        while (await reader.ReadAsync(cancellationToken))
        {
            reports.Add(new GatewayRuntimeReport(
                reader.GetString(0),
                reader.GetFieldValue<DateTimeOffset>(1),
                reader.GetFieldValue<DateTimeOffset>(2),
                JsonSerializer.Deserialize<GatewayDriverManifestReport[]>(reader.GetString(3), JsonOptions) ?? [],
                JsonSerializer.Deserialize<GatewayDriverInstanceReport[]>(reader.GetString(4), JsonOptions) ?? [],
                reader.IsDBNull(5) ? null : JsonSerializer.Deserialize<GatewayHostMetrics>(reader.GetString(5), JsonOptions), reader.GetBoolean(6), reader.GetFieldValue<Guid[]>(7), reader.IsDBNull(8) ? null : JsonSerializer.Deserialize<GatewayEdgeReport>(reader.GetString(8), JsonOptions))
            { MessagingEnabled = reader.GetBoolean(9) });
        }

        return reports;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
