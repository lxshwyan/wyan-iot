using System.Text;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Telemetry;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlMessageDeduplicationStore(PostgreSqlOptions options) : IMessageDeduplicationStore
{
    public async ValueTask<bool> TryAcceptAsync(Guid tenantId, string messageId, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO ingested_device_messages (tenant_id, message_id, expires_at) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(messageId);
        command.Parameters.AddWithValue(expiresAt);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<int> DeleteExpiredAsync(DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM ingested_device_messages WHERE ctid IN (SELECT ctid FROM ingested_device_messages WHERE expires_at<=$1 LIMIT $2);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask ReleaseAsync(Guid tenantId, string messageId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM ingested_device_messages WHERE tenant_id=$1 AND message_id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(messageId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

public sealed class PostgreSqlLatestDeviceStateStore(PostgreSqlOptions options) : ILatestDeviceStateStore
{
    public async ValueTask<bool> ApplyAsync(LatestPointValue value, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO device_latest_values
                (tenant_id, device_id, point_id, value_json, observed_at, received_at, sequence, quality, source, message_id)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
            ON CONFLICT (tenant_id, device_id, point_id) DO UPDATE SET
                value_json = EXCLUDED.value_json,
                observed_at = EXCLUDED.observed_at,
                received_at = EXCLUDED.received_at,
                sequence = EXCLUDED.sequence,
                quality = EXCLUDED.quality,
                source = EXCLUDED.source,
                message_id = EXCLUDED.message_id
            WHERE
                (EXCLUDED.sequence IS NOT NULL AND device_latest_values.sequence IS NOT NULL AND EXCLUDED.sequence > device_latest_values.sequence)
                OR ((EXCLUDED.sequence IS NULL OR device_latest_values.sequence IS NULL)
                    AND (EXCLUDED.observed_at, EXCLUDED.received_at) > (device_latest_values.observed_at, device_latest_values.received_at));
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddLatestParameters(command, value);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<IReadOnlyList<LatestPointValue>> GetAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT point_id, value_json::text, observed_at, received_at, sequence, quality, source, message_id FROM device_latest_values WHERE tenant_id=$1 AND device_id=$2 ORDER BY point_id;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<LatestPointValue>();
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(new LatestPointValue(
                tenantId, deviceId, reader.GetString(0), ParseJson(reader.GetString(1)), reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetFieldValue<DateTimeOffset>(3), reader.IsDBNull(4) ? null : reader.GetInt64(4),
                (TelemetryQuality)reader.GetInt16(5), (DeviceMessageSource)reader.GetInt16(6), reader.GetString(7)));
        }
        return values;
    }

    public async ValueTask<IReadOnlySet<Guid>> GetReportedDevicesAsync(Guid tenantId, IReadOnlySet<Guid> deviceIds, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT DISTINCT device_id FROM device_latest_values
            WHERE tenant_id=$1 AND device_id=ANY($2) AND source<>$3
            """, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(deviceIds.ToArray());
        command.Parameters.AddWithValue((short)DeviceMessageSource.Calculation);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var ids = new HashSet<Guid>();
        while (await reader.ReadAsync(ct)) ids.Add(reader.GetGuid(0));
        return ids;
    }

    private static void AddLatestParameters(NpgsqlCommand command, LatestPointValue value)
    {
        command.Parameters.AddWithValue(value.TenantId);
        command.Parameters.AddWithValue(value.DeviceId);
        command.Parameters.AddWithValue(value.PointId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = value.Value.GetRawText() });
        command.Parameters.AddWithValue(value.ObservedAt);
        command.Parameters.AddWithValue(value.ReceivedAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)value.Sequence ?? DBNull.Value });
        command.Parameters.AddWithValue((short)value.Quality);
        command.Parameters.AddWithValue((short)value.Source);
        command.Parameters.AddWithValue(value.MessageId);
    }

    internal static JsonElement ParseJson(string json) => JsonDocument.Parse(json).RootElement.Clone();
}

public sealed class PostgreSqlDeviceShadowStore(PostgreSqlOptions options) : IDeviceShadowStore
{
    public async ValueTask<DeviceShadow?> FindAsync(Guid tenantId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT desired_json::text, desired_version, reported_json::text, reported_version, updated_at FROM device_shadows WHERE tenant_id=$1 AND device_id=$2"
                + (System.Transactions.Transaction.Current is null ? ";" : " FOR UPDATE;"),
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new DeviceShadow(
            tenantId, deviceId, ParseMap(reader.GetString(0)), reader.GetInt64(1),
            ParseMap(reader.GetString(2)), reader.GetInt64(3), reader.GetFieldValue<DateTimeOffset>(4));
    }

    public async ValueTask UpsertAsync(DeviceShadow shadow, long expectedDesiredVersion, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO device_shadows
                (tenant_id, device_id, desired_json, desired_version, reported_json, reported_version, updated_at)
            SELECT $1, $2, $3, $4, $5, $6, $7
            WHERE $8 = 0 OR EXISTS (SELECT 1 FROM device_shadows WHERE tenant_id=$1 AND device_id=$2 AND desired_version=$8)
            ON CONFLICT (tenant_id, device_id) DO UPDATE SET
                desired_json = CASE WHEN EXCLUDED.desired_version > $8 THEN EXCLUDED.desired_json ELSE device_shadows.desired_json END,
                desired_version = GREATEST(EXCLUDED.desired_version, device_shadows.desired_version),
                reported_json = CASE WHEN EXCLUDED.desired_version = $8 AND EXCLUDED.reported_version >= device_shadows.reported_version THEN device_shadows.reported_json || EXCLUDED.reported_json ELSE device_shadows.reported_json END,
                reported_version = CASE WHEN EXCLUDED.desired_version = $8 THEN GREATEST(EXCLUDED.reported_version, device_shadows.reported_version) ELSE device_shadows.reported_version END,
                updated_at = GREATEST(EXCLUDED.updated_at, device_shadows.updated_at)
            WHERE device_shadows.desired_version = $8;
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(shadow.TenantId);
        command.Parameters.AddWithValue(shadow.DeviceId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(shadow.Desired) });
        command.Parameters.AddWithValue(shadow.DesiredVersion);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(shadow.Reported) });
        command.Parameters.AddWithValue(shadow.ReportedVersion);
        command.Parameters.AddWithValue(shadow.UpdatedAt);
        command.Parameters.AddWithValue(expectedDesiredVersion);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new DomainRuleException("shadow.version_conflict", "Shadow was modified by another request.");
    }

    private static IReadOnlyDictionary<string, JsonElement> ParseMap(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new Dictionary<string, JsonElement>();
}

public sealed class PostgreSqlTelemetryTimeSeriesStore(PostgreSqlOptions options) : ITelemetryTimeSeriesStore
{
    public async ValueTask WriteBatchAsync(IReadOnlyList<TelemetryPointSample> samples, CancellationToken cancellationToken = default)
    {
        if (samples.Count == 0) return;
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var importer = await connection.BeginBinaryImportAsync(
            "COPY telemetry_samples (message_id, tenant_id, device_id, gateway_id, profile_id, profile_version, point_id, value_json, observed_at, received_at, sequence, quality, source, correlation_id, is_late) FROM STDIN (FORMAT BINARY)",
            cancellationToken);
        foreach (var sample in samples)
        {
            await importer.StartRowAsync(cancellationToken);
            await importer.WriteAsync(sample.MessageId, NpgsqlDbType.Varchar, cancellationToken);
            await importer.WriteAsync(sample.TenantId, NpgsqlDbType.Uuid, cancellationToken);
            await importer.WriteAsync(sample.DeviceId, NpgsqlDbType.Uuid, cancellationToken);
            if (sample.GatewayId is { } gatewayId) await importer.WriteAsync(gatewayId, NpgsqlDbType.Uuid, cancellationToken); else await importer.WriteNullAsync(cancellationToken);
            await importer.WriteAsync(sample.ProfileId, NpgsqlDbType.Uuid, cancellationToken);
            await importer.WriteAsync(sample.ProfileVersion, NpgsqlDbType.Integer, cancellationToken);
            await importer.WriteAsync(sample.PointId, NpgsqlDbType.Varchar, cancellationToken);
            await importer.WriteAsync(sample.Value.GetRawText(), NpgsqlDbType.Jsonb, cancellationToken);
            await importer.WriteAsync(sample.ObservedAt, NpgsqlDbType.TimestampTz, cancellationToken);
            await importer.WriteAsync(sample.ReceivedAt, NpgsqlDbType.TimestampTz, cancellationToken);
            if (sample.Sequence is { } sequence) await importer.WriteAsync(sequence, NpgsqlDbType.Bigint, cancellationToken); else await importer.WriteNullAsync(cancellationToken);
            await importer.WriteAsync((short)sample.Quality, NpgsqlDbType.Smallint, cancellationToken);
            await importer.WriteAsync((short)sample.Source, NpgsqlDbType.Smallint, cancellationToken);
            await importer.WriteAsync(sample.CorrelationId, NpgsqlDbType.Varchar, cancellationToken);
            await importer.WriteAsync(sample.Late, NpgsqlDbType.Boolean, cancellationToken);
        }
        await importer.CompleteAsync(cancellationToken);
    }

    public async ValueTask<TelemetryHistoryPage> QueryAsync(TelemetryHistoryQuery query, CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);
        var cursor = DecodeCursor(query.Cursor);
        var sql = new StringBuilder(
            "SELECT message_id, tenant_id, device_id, gateway_id, profile_id, profile_version, point_id, value_json::text, observed_at, received_at, sequence, quality, source, correlation_id, is_late FROM telemetry_samples WHERE tenant_id=$1 AND device_id=$2 AND observed_at >= $3 AND observed_at < $4");
        if (query.PointId is not null) sql.Append(" AND point_id=$5");
        if (cursor is not null) sql.Append(query.PointId is null ? " AND (observed_at, message_id, point_id) > ($5, $6, $7)" : " AND (observed_at, message_id, point_id) > ($6, $7, $8)");
        if (query.ProfileId is not null) sql.Append(" AND profile_id=$").Append(5 + (query.PointId is null ? 0 : 1) + (cursor is null ? 0 : 3));
        sql.Append(" ORDER BY observed_at, message_id, point_id LIMIT ").Append(query.Limit + 1).Append(';');

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql.ToString(), connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(query.TenantId);
        command.Parameters.AddWithValue(query.DeviceId);
        command.Parameters.AddWithValue(query.From);
        command.Parameters.AddWithValue(query.To);
        if (query.PointId is not null) command.Parameters.AddWithValue(query.PointId);
        if (cursor is not null)
        {
            command.Parameters.AddWithValue(cursor.ObservedAt);
            command.Parameters.AddWithValue(cursor.MessageId);
            command.Parameters.AddWithValue(cursor.PointId);
        }
        if (query.ProfileId is { } version) command.Parameters.AddWithValue(version);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<TelemetryPointSample>(query.Limit + 1);
        while (await reader.ReadAsync(cancellationToken)) items.Add(ReadSample(reader));
        var hasMore = items.Count > query.Limit;
        if (hasMore) items.RemoveAt(items.Count - 1);
        var next = hasMore ? EncodeCursor(items[^1]) : null;
        return new TelemetryHistoryPage(items, next, hasMore);
    }

    public async ValueTask<IReadOnlyList<TelemetryAggregate>> AggregateAsync(TelemetryHistoryQuery query, TimeSpan bucket, CancellationToken cancellationToken = default)
    {
        ValidateQuery(query);
        if (bucket < TimeSpan.FromSeconds(1) || bucket > TimeSpan.FromDays(365))
            throw new DomainRuleException("telemetry.bucket_invalid", "Aggregation bucket must be between one second and 365 days.");
        var pointClause = query.PointId is null ? string.Empty : " AND point_id=$6";
        var profileClause = query.ProfileId is null ? string.Empty : " AND profile_id=$" + (query.PointId is null ? 6 : 7);
        var sql = $"""
            SELECT date_bin($5::interval, observed_at, '2000-01-01T00:00:00Z'::timestamptz) AS bucket,
                   count(*), min(CASE WHEN jsonb_typeof(value_json)='number' THEN value_json::text::double precision END),
                   max(CASE WHEN jsonb_typeof(value_json)='number' THEN value_json::text::double precision END),
                   avg(CASE WHEN jsonb_typeof(value_json)='number' THEN value_json::text::double precision END),
                   sum(CASE WHEN jsonb_typeof(value_json)='number' THEN value_json::text::double precision END),
                   CASE WHEN bool_and(quality=0) THEN 0 ELSE 1 END
            FROM telemetry_samples
            WHERE tenant_id=$1 AND device_id=$2 AND observed_at >= $3 AND observed_at < $4{pointClause}{profileClause}
            GROUP BY bucket ORDER BY bucket LIMIT {query.Limit};
            """;
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(query.TenantId);
        command.Parameters.AddWithValue(query.DeviceId);
        command.Parameters.AddWithValue(query.From);
        command.Parameters.AddWithValue(query.To);
        command.Parameters.AddWithValue(bucket);
        if (query.PointId is not null) command.Parameters.AddWithValue(query.PointId);
        if (query.ProfileId is { } version) command.Parameters.AddWithValue(version);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<TelemetryAggregate>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new TelemetryAggregate(
                reader.GetFieldValue<DateTimeOffset>(0), reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetDouble(2), reader.IsDBNull(3) ? null : reader.GetDouble(3),
                reader.IsDBNull(4) ? null : reader.GetDouble(4), reader.IsDBNull(5) ? null : reader.GetDouble(5),
                (TelemetryQuality)reader.GetInt16(6)));
        }
        return result;
    }

    public async ValueTask<CounterAggregation> CounterAsync(TelemetryHistoryQuery query, bool resetToZero, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(query.PointId)) throw new ArgumentException("A counter point is required.", nameof(query));
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            WITH samples AS (
                SELECT DISTINCT ON (observed_at) observed_at,
                    CASE WHEN quality=0 AND jsonb_typeof(value_json)='number' THEN value_json::text::double precision END AS value
                FROM telemetry_samples
                WHERE tenant_id=$1 AND device_id=$2 AND point_id=$3 AND observed_at >= $4 AND observed_at < $5 AND ($7::uuid IS NULL OR profile_id=$7)
                ORDER BY observed_at, received_at DESC, message_id DESC
            ), ordered AS (
                SELECT observed_at,value,lag(value) OVER (ORDER BY observed_at) AS previous FROM samples
            )
            SELECT count(value)::integer, count(*) FILTER (WHERE value IS NULL)::integer,
                count(*) FILTER (WHERE value<previous)::integer,
                coalesce(sum(CASE WHEN value>=previous THEN value-previous WHEN value<previous AND $6 THEN greatest(0,value) ELSE 0 END),0),
                min(observed_at),max(observed_at)
            FROM ordered;
            """, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(query.TenantId); command.Parameters.AddWithValue(query.DeviceId);
        command.Parameters.AddWithValue(query.PointId); command.Parameters.AddWithValue(query.From); command.Parameters.AddWithValue(query.To);
        command.Parameters.AddWithValue(resetToZero);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = query.ProfileId is { } profileId ? profileId : DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(ct); await reader.ReadAsync(ct);
        var count = reader.GetInt32(0);
        return new(count < 2 ? null : reader.GetDouble(3), count, reader.GetInt32(2), reader.GetInt32(1),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5));
    }

    public async ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "DELETE FROM telemetry_samples WHERE ctid IN (SELECT ctid FROM telemetry_samples WHERE tenant_id=$1 AND observed_at<$2 LIMIT $3);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(cutoff);
        command.Parameters.AddWithValue(batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static TelemetryPointSample ReadSample(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3),
        reader.GetGuid(4), reader.GetInt32(5), reader.GetString(6), PostgreSqlLatestDeviceStateStore.ParseJson(reader.GetString(7)),
        reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetInt64(10),
        (TelemetryQuality)reader.GetInt16(11), (DeviceMessageSource)reader.GetInt16(12), reader.GetString(13), reader.GetBoolean(14));

    private static void ValidateQuery(TelemetryHistoryQuery query)
    {
        if (query.TenantId == Guid.Empty || query.DeviceId == Guid.Empty || query.From >= query.To || query.Limit is < 1 or > 10_000)
            throw new DomainRuleException("telemetry.query_invalid", "Telemetry query is invalid.");
    }

    private sealed record Cursor(DateTimeOffset ObservedAt, string MessageId, string PointId);
    private static string EncodeCursor(TelemetryPointSample sample) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Cursor(sample.ObservedAt, sample.MessageId, sample.PointId))));
    private static Cursor? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            return JsonSerializer.Deserialize<Cursor>(Encoding.UTF8.GetString(Convert.FromBase64String(cursor)))
                ?? throw new FormatException();
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            throw new DomainRuleException("pagination.cursor_invalid", "Cursor is invalid.");
        }
    }
}

public sealed class PostgreSqlDeviceEventStore(PostgreSqlOptions options) : IDeviceEventStore
{
    public async ValueTask WriteBatchAsync(IReadOnlyList<DeviceEvent> events, CancellationToken cancellationToken = default)
    {
        if (events.Count == 0) return;
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var importer = await connection.BeginBinaryImportAsync(
            "COPY device_events (message_id, tenant_id, device_id, gateway_id, profile_id, profile_version, event_type, payload_json, observed_at, received_at, sequence, quality, source, correlation_id) FROM STDIN (FORMAT BINARY)",
            cancellationToken);
        foreach (var item in events)
        {
            await importer.StartRowAsync(cancellationToken);
            await importer.WriteAsync(item.MessageId, NpgsqlDbType.Varchar, cancellationToken);
            await importer.WriteAsync(item.TenantId, NpgsqlDbType.Uuid, cancellationToken);
            await importer.WriteAsync(item.DeviceId, NpgsqlDbType.Uuid, cancellationToken);
            if (item.GatewayId is { } gatewayId) await importer.WriteAsync(gatewayId, NpgsqlDbType.Uuid, cancellationToken); else await importer.WriteNullAsync(cancellationToken);
            await importer.WriteAsync(item.ProfileId, NpgsqlDbType.Uuid, cancellationToken);
            await importer.WriteAsync(item.ProfileVersion, NpgsqlDbType.Integer, cancellationToken);
            await importer.WriteAsync(item.EventType, NpgsqlDbType.Varchar, cancellationToken);
            await importer.WriteAsync(item.Payload.GetRawText(), NpgsqlDbType.Jsonb, cancellationToken);
            await importer.WriteAsync(item.ObservedAt, NpgsqlDbType.TimestampTz, cancellationToken);
            await importer.WriteAsync(item.ReceivedAt, NpgsqlDbType.TimestampTz, cancellationToken);
            if (item.Sequence is { } sequence) await importer.WriteAsync(sequence, NpgsqlDbType.Bigint, cancellationToken); else await importer.WriteNullAsync(cancellationToken);
            await importer.WriteAsync((short)item.Quality, NpgsqlDbType.Smallint, cancellationToken);
            await importer.WriteAsync((short)item.Source, NpgsqlDbType.Smallint, cancellationToken);
            await importer.WriteAsync(item.CorrelationId, NpgsqlDbType.Varchar, cancellationToken);
        }
        await importer.CompleteAsync(cancellationToken);
    }

    public async ValueTask<DeviceEventPage> QueryAsync(DeviceEventQuery query, CancellationToken cancellationToken = default)
    {
        Validate(query);
        var cursor = DecodeCursor(query.Cursor);
        var sql = new StringBuilder(
            "SELECT message_id, tenant_id, device_id, gateway_id, profile_id, profile_version, event_type, payload_json::text, observed_at, received_at, sequence, quality, source, correlation_id FROM device_events WHERE tenant_id=$1 AND device_id=$2 AND observed_at >= $3 AND observed_at < $4");
        if (query.EventType is not null) sql.Append(" AND event_type=$5");
        if (cursor is not null) sql.Append(query.EventType is null ? " AND (observed_at, message_id) < ($5, $6)" : " AND (observed_at, message_id) < ($6, $7)");
        sql.Append(" ORDER BY observed_at DESC, message_id DESC LIMIT ").Append(query.Limit + 1).Append(';');

        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql.ToString(), connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(query.TenantId);
        command.Parameters.AddWithValue(query.DeviceId);
        command.Parameters.AddWithValue(query.From);
        command.Parameters.AddWithValue(query.To);
        if (query.EventType is not null) command.Parameters.AddWithValue(query.EventType);
        if (cursor is not null)
        {
            command.Parameters.AddWithValue(cursor.ObservedAt);
            command.Parameters.AddWithValue(cursor.MessageId);
        }
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<DeviceEvent>(query.Limit + 1);
        while (await reader.ReadAsync(cancellationToken)) items.Add(Read(reader));
        var hasMore = items.Count > query.Limit;
        if (hasMore) items.RemoveAt(items.Count - 1);
        return new DeviceEventPage(items, hasMore ? EncodeCursor(items[^1]) : null, hasMore);
    }

    public async ValueTask<int> DeleteBeforeAsync(Guid tenantId, DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "DELETE FROM device_events WHERE ctid IN (SELECT ctid FROM device_events WHERE tenant_id=$1 AND observed_at<$2 LIMIT $3);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(cutoff);
        command.Parameters.AddWithValue(batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DeviceEvent Read(NpgsqlDataReader reader) => new(
        reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3),
        reader.GetGuid(4), reader.GetInt32(5), reader.GetString(6), PostgreSqlLatestDeviceStateStore.ParseJson(reader.GetString(7)),
        reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9), reader.IsDBNull(10) ? null : reader.GetInt64(10),
        (TelemetryQuality)reader.GetInt16(11), (DeviceMessageSource)reader.GetInt16(12), reader.GetString(13));

    private static void Validate(DeviceEventQuery query)
    {
        if (query.TenantId == Guid.Empty || query.DeviceId == Guid.Empty || query.From >= query.To || query.Limit is < 1 or > 10_000)
            throw new DomainRuleException("event.query_invalid", "Device event query is invalid.");
    }

    private sealed record Cursor(DateTimeOffset ObservedAt, string MessageId);
    private static string EncodeCursor(DeviceEvent item) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Cursor(item.ObservedAt, item.MessageId))));
    private static Cursor? DecodeCursor(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return null;
        try
        {
            return JsonSerializer.Deserialize<Cursor>(Encoding.UTF8.GetString(Convert.FromBase64String(cursor))) ?? throw new FormatException();
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            throw new DomainRuleException("pagination.cursor_invalid", "Cursor is invalid.");
        }
    }
}
