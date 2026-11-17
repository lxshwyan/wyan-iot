using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Integrations;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlApiClientStore(PostgreSqlOptions options) : IApiClientStore
{
    private const string Columns = "id,tenant_id,name,secret_hash,scopes,status,created_at,revoked_at";
    public async ValueTask AddAsync(ApiClient client, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("INSERT INTO api_clients (id,tenant_id,name,secret_hash,scopes,status,created_at,revoked_at) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, client);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
    public async ValueTask<ApiClient?> FindAsync(Guid clientId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM api_clients WHERE id=$1;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(clientId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }
    public async ValueTask<IReadOnlyList<ApiClient>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM api_clients WHERE tenant_id=$1 ORDER BY name;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<ApiClient>(); while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader)); return values;
    }
    public async ValueTask UpdateAsync(ApiClient client, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("UPDATE api_clients SET name=$3,secret_hash=$4,scopes=$5,status=$6,created_at=$7,revoked_at=$8 WHERE id=$1 AND tenant_id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, client);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) throw new DomainRuleException("integration.client_not_found", "API client was not found.");
    }
    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken token) { var value = new NpgsqlConnection(options.ConnectionString); await value.OpenAsync(token); return value; }
    private static ApiClient Read(NpgsqlDataReader reader) => new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<string[]>(4).ToHashSet(StringComparer.Ordinal), (ApiClientStatus)reader.GetInt16(5), reader.GetFieldValue<DateTimeOffset>(6), reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7));
    private static void Add(NpgsqlCommand command, ApiClient client)
    {
        command.Parameters.AddWithValue(client.Id); command.Parameters.AddWithValue(client.TenantId); command.Parameters.AddWithValue(client.Name); command.Parameters.AddWithValue(client.SecretHash);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = client.Scopes.Order(StringComparer.Ordinal).ToArray() });
        command.Parameters.AddWithValue((short)client.Status); command.Parameters.AddWithValue(client.CreatedAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)client.RevokedAt ?? DBNull.Value });
    }
}

public sealed class PostgreSqlApiAccessTokenStore(PostgreSqlOptions options) : IApiAccessTokenStore
{
    public async ValueTask AddAsync(ApiAccessToken token, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString); await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("INSERT INTO api_access_tokens (id,client_id,tenant_id,token_hash,scopes,created_at,expires_at,revoked_at) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(token.Id); command.Parameters.AddWithValue(token.ClientId); command.Parameters.AddWithValue(token.TenantId); command.Parameters.AddWithValue(token.TokenHash);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = token.Scopes.Order(StringComparer.Ordinal).ToArray() });
        command.Parameters.AddWithValue(token.CreatedAt); command.Parameters.AddWithValue(token.ExpiresAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)token.RevokedAt ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
    public async ValueTask<ApiAccessToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString); await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT id,client_id,tenant_id,token_hash,scopes,created_at,expires_at,revoked_at FROM api_access_tokens WHERE token_hash=$1;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tokenHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? new ApiAccessToken(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetFieldValue<string[]>(4).ToHashSet(StringComparer.Ordinal), reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6), reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7)) : null;
    }
}

public sealed class PostgreSqlWebhookSubscriptionStore(PostgreSqlOptions options) : IWebhookSubscriptionStore
{
    private const string Columns = "id,tenant_id,name,endpoint,event_types,protected_signing_secret,status,created_at";
    public async ValueTask AddAsync(WebhookSubscription item, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("INSERT INTO webhook_subscriptions (id,tenant_id,name,endpoint,event_types,protected_signing_secret,status,created_at) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(item.Id); command.Parameters.AddWithValue(item.TenantId); command.Parameters.AddWithValue(item.Name); command.Parameters.AddWithValue(item.Endpoint.AbsoluteUri);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = item.EventTypes.Order(StringComparer.Ordinal).ToArray() });
        command.Parameters.AddWithValue(item.ProtectedSigningSecret); command.Parameters.AddWithValue((short)item.Status); command.Parameters.AddWithValue(item.CreatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
    public async ValueTask<WebhookSubscription?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken); await using var command = new NpgsqlCommand($"SELECT {Columns} FROM webhook_subscriptions WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId); command.Parameters.AddWithValue(id); await using var reader = await command.ExecuteReaderAsync(cancellationToken); return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }
    public async ValueTask<IReadOnlyList<WebhookSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) => await ListWhereAsync(tenantId, null, cancellationToken);
    public async ValueTask<IReadOnlyList<WebhookSubscription>> ListForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default) => await ListWhereAsync(tenantId, eventType, cancellationToken);
    private async ValueTask<IReadOnlyList<WebhookSubscription>> ListWhereAsync(Guid tenantId, string? eventType, CancellationToken token)
    {
        await using var connection = await OpenAsync(token); var sql = $"SELECT {Columns} FROM webhook_subscriptions WHERE tenant_id=$1" + (eventType is null ? string.Empty : " AND status=1 AND $2=ANY(event_types)") + " ORDER BY name;";
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds }; command.Parameters.AddWithValue(tenantId); if (eventType is not null) command.Parameters.AddWithValue(eventType);
        await using var reader = await command.ExecuteReaderAsync(token); var values = new List<WebhookSubscription>(); while (await reader.ReadAsync(token)) values.Add(Read(reader)); return values;
    }
    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken token) { var value = new NpgsqlConnection(options.ConnectionString); await value.OpenAsync(token); return value; }
    private static WebhookSubscription Read(NpgsqlDataReader reader) => new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), new Uri(reader.GetString(3)), reader.GetFieldValue<string[]>(4).ToHashSet(StringComparer.Ordinal), reader.GetString(5), (WebhookStatus)reader.GetInt16(6), reader.GetFieldValue<DateTimeOffset>(7));
}

public sealed class PostgreSqlWebhookDeliveryStore(PostgreSqlOptions options) : IWebhookDeliveryStore
{
    private const string Columns = "id,subscription_id,tenant_id,event_type,correlation_id,payload::text,status,attempt_count,created_at,next_attempt_at,delivered_at,last_error,revision";
    public async ValueTask AddAsync(WebhookDelivery item, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken); await using var command = new NpgsqlCommand("INSERT INTO webhook_deliveries (id,subscription_id,tenant_id,event_type,correlation_id,payload,status,attempt_count,created_at,next_attempt_at,delivered_at,last_error,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13) ON CONFLICT (id) DO NOTHING;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, item); await command.ExecuteNonQueryAsync(cancellationToken);
    }
    public async ValueTask<IReadOnlyList<WebhookDelivery>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"WITH due AS (SELECT id FROM webhook_deliveries WHERE status=1 AND next_attempt_at<=$1 ORDER BY next_attempt_at FOR UPDATE SKIP LOCKED LIMIT $2) UPDATE webhook_deliveries d SET next_attempt_at=$1 + interval '2 minutes' FROM due WHERE d.id=due.id RETURNING {string.Join(',', Columns.Split(',').Select(column => "d." + column.Replace("::text", "") + (column.EndsWith("::text", StringComparison.Ordinal) ? "::text" : string.Empty)))};", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now); command.Parameters.AddWithValue(Math.Clamp(limit, 1, 1000)); return await ReadManyAsync(command, cancellationToken);
    }
    public async ValueTask<bool> TryUpdateAsync(WebhookDelivery item, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken); await using var command = new NpgsqlCommand("UPDATE webhook_deliveries SET status=$7,attempt_count=$8,next_attempt_at=$10,delivered_at=$11,last_error=$12,revision=$13 WHERE id=$1 AND revision=$14;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, item); command.Parameters.AddWithValue(expectedRevision); return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }
    public async ValueTask<IReadOnlyList<WebhookDelivery>> ListAsync(Guid tenantId, WebhookDeliveryStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken); await using var command = new NpgsqlCommand($"SELECT {Columns} FROM webhook_deliveries WHERE tenant_id=$1 AND ($2::smallint IS NULL OR status=$2) ORDER BY created_at DESC LIMIT $3;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId); command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = status is null ? DBNull.Value : (short)status.Value }); command.Parameters.AddWithValue(Math.Clamp(limit, 1, 1000)); return await ReadManyAsync(command, cancellationToken);
    }
    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken token) { var value = new NpgsqlConnection(options.ConnectionString); await value.OpenAsync(token); return value; }
    private static async ValueTask<IReadOnlyList<WebhookDelivery>> ReadManyAsync(NpgsqlCommand command, CancellationToken token) { await using var reader = await command.ExecuteReaderAsync(token); var values = new List<WebhookDelivery>(); while (await reader.ReadAsync(token)) values.Add(Read(reader)); return values; }
    private static WebhookDelivery Read(NpgsqlDataReader reader) => new(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), JsonDocument.Parse(reader.GetString(5)).RootElement.Clone(), (WebhookDeliveryStatus)reader.GetInt16(6), reader.GetInt32(7), reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10), reader.IsDBNull(11) ? null : reader.GetString(11), reader.GetInt64(12));
    private static void Add(NpgsqlCommand command, WebhookDelivery item)
    {
        command.Parameters.AddWithValue(item.Id); command.Parameters.AddWithValue(item.SubscriptionId); command.Parameters.AddWithValue(item.TenantId); command.Parameters.AddWithValue(item.EventType); command.Parameters.AddWithValue(item.CorrelationId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = item.Payload.GetRawText() }); command.Parameters.AddWithValue((short)item.Status); command.Parameters.AddWithValue(item.AttemptCount); command.Parameters.AddWithValue(item.CreatedAt); command.Parameters.AddWithValue(item.NextAttemptAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)item.DeliveredAt ?? DBNull.Value }); command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)item.LastError ?? DBNull.Value }); command.Parameters.AddWithValue(item.Revision);
    }
}

public sealed class PostgreSqlDataSinkSubscriptionStore(PostgreSqlOptions options) : IDataSinkSubscriptionStore
{
    private const string Columns = "id,tenant_id,name,kind,event_types,protected_configuration,status,created_at";

    public async ValueTask AddAsync(DataSinkSubscription item, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO data_sink_subscriptions (id,tenant_id,name,kind,event_types,protected_configuration,status,created_at) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(item.Id);
        command.Parameters.AddWithValue(item.TenantId);
        command.Parameters.AddWithValue(item.Name);
        command.Parameters.AddWithValue((short)item.Kind);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, Value = item.EventTypes.Order(StringComparer.Ordinal).ToArray() });
        command.Parameters.AddWithValue(item.ProtectedConfiguration);
        command.Parameters.AddWithValue((short)item.Status);
        command.Parameters.AddWithValue(item.CreatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<DataSinkSubscription?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM data_sink_subscriptions WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public ValueTask<IReadOnlyList<DataSinkSubscription>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ListWhereAsync(tenantId, null, cancellationToken);

    public ValueTask<IReadOnlyList<DataSinkSubscription>> ListForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default) =>
        ListWhereAsync(tenantId, eventType, cancellationToken);

    private async ValueTask<IReadOnlyList<DataSinkSubscription>> ListWhereAsync(Guid tenantId, string? eventType, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var sql = $"SELECT {Columns} FROM data_sink_subscriptions WHERE tenant_id=$1"
            + (eventType is null ? string.Empty : " AND status=1 AND $2=ANY(event_types)")
            + " ORDER BY name;";
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        if (eventType is not null) command.Parameters.AddWithValue(eventType);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<DataSinkSubscription>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static DataSinkSubscription Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetString(2),
        (DataSinkKind)reader.GetInt16(3),
        reader.GetFieldValue<string[]>(4).ToHashSet(StringComparer.Ordinal),
        reader.GetString(5),
        (DataSinkStatus)reader.GetInt16(6),
        reader.GetFieldValue<DateTimeOffset>(7));
}

public sealed class PostgreSqlDataSinkDeliveryStore(PostgreSqlOptions options) : IDataSinkDeliveryStore
{
    private const string Columns = "id,subscription_id,tenant_id,event_type,correlation_id,payload::text,status,attempt_count,created_at,next_attempt_at,delivered_at,last_error,revision";

    public async ValueTask AddAsync(DataSinkDelivery item, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO data_sink_deliveries (id,subscription_id,tenant_id,event_type,correlation_id,payload,status,attempt_count,created_at,next_attempt_at,delivered_at,last_error,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13) ON CONFLICT (id) DO NOTHING;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, item);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DataSinkDelivery>> ListDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        const string returning = "d.id,d.subscription_id,d.tenant_id,d.event_type,d.correlation_id,d.payload::text,d.status,d.attempt_count,d.created_at,d.next_attempt_at,d.delivered_at,d.last_error,d.revision";
        await using var command = new NpgsqlCommand(
            $"WITH due AS (SELECT id FROM data_sink_deliveries WHERE status=1 AND next_attempt_at<=$1 ORDER BY next_attempt_at FOR UPDATE SKIP LOCKED LIMIT $2) UPDATE data_sink_deliveries d SET next_attempt_at=$1 + interval '2 minutes' FROM due WHERE d.id=due.id RETURNING {returning};",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(Math.Clamp(limit, 1, 1_000));
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<bool> TryUpdateAsync(DataSinkDelivery item, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE data_sink_deliveries SET status=$7,attempt_count=$8,next_attempt_at=$10,delivered_at=$11,last_error=$12,revision=$13 WHERE id=$1 AND revision=$14;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, item);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<IReadOnlyList<DataSinkDelivery>> ListAsync(Guid tenantId, DataSinkDeliveryStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM data_sink_deliveries WHERE tenant_id=$1 AND ($2::smallint IS NULL OR status=$2) ORDER BY created_at DESC LIMIT $3;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = status is null ? DBNull.Value : (short)status.Value });
        command.Parameters.AddWithValue(Math.Clamp(limit, 1, 1_000));
        return await ReadManyAsync(command, cancellationToken);
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async ValueTask<IReadOnlyList<DataSinkDelivery>> ReadManyAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<DataSinkDelivery>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    private static DataSinkDelivery Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
        JsonDocument.Parse(reader.GetString(5)).RootElement.Clone(), (DataSinkDeliveryStatus)reader.GetInt16(6),
        reader.GetInt32(7), reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9),
        reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10),
        reader.IsDBNull(11) ? null : reader.GetString(11), reader.GetInt64(12));

    private static void Add(NpgsqlCommand command, DataSinkDelivery item)
    {
        command.Parameters.AddWithValue(item.Id);
        command.Parameters.AddWithValue(item.SubscriptionId);
        command.Parameters.AddWithValue(item.TenantId);
        command.Parameters.AddWithValue(item.EventType);
        command.Parameters.AddWithValue(item.CorrelationId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = item.Payload.GetRawText() });
        command.Parameters.AddWithValue((short)item.Status);
        command.Parameters.AddWithValue(item.AttemptCount);
        command.Parameters.AddWithValue(item.CreatedAt);
        command.Parameters.AddWithValue(item.NextAttemptAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)item.DeliveredAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)item.LastError ?? DBNull.Value });
        command.Parameters.AddWithValue(item.Revision);
    }
}
