using System.Text.Json;
using IoTPlatform.Modules.Tenancy;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlTenantDashboardStore(PostgreSqlOptions options) : ITenantDashboardStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Columns = "id,tenant_id,name,widgets::text,revision,created_at,updated_at";

    public async ValueTask<TenantDashboard?> FindAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM tenant_dashboards WHERE tenant_id=$1;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask AddAsync(TenantDashboard dashboard, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO tenant_dashboards (id,tenant_id,name,widgets,revision,created_at,updated_at) VALUES ($1,$2,$3,$4,$5,$6,$7);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, dashboard);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<bool> TryUpdateAsync(TenantDashboard dashboard, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE tenant_dashboards SET name=$3,widgets=$4,revision=$5,updated_at=$7 WHERE tenant_id=$2 AND revision=$8;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, dashboard);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static TenantDashboard Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
        JsonSerializer.Deserialize<DashboardWidget[]>(reader.GetString(3), JsonOptions) ?? [],
        reader.GetInt64(4), reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6));

    private static void Add(NpgsqlCommand command, TenantDashboard dashboard)
    {
        command.Parameters.AddWithValue(dashboard.Id);
        command.Parameters.AddWithValue(dashboard.TenantId);
        command.Parameters.AddWithValue(dashboard.Name);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(dashboard.Widgets, JsonOptions) });
        command.Parameters.AddWithValue(dashboard.Revision);
        command.Parameters.AddWithValue(dashboard.CreatedAt);
        command.Parameters.AddWithValue(dashboard.UpdatedAt);
    }
}
