using IoTPlatform.Modules.Commands;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlCommandHistoryStore(PostgreSqlOptions options) : ICommandHistoryStore
{
    // Each branch projects one record before applying the common search, totals and pagination.
    private static readonly string CommandStatus = "CASE c.status " + string.Join(" ",
        Enum.GetValues<DeviceCommandStatus>().Select(s => $"WHEN {(short)s} THEN '{s}'")) + " END";

    private static readonly string Commands = $"""
        SELECT c.id, c.command_type, {CommandStatus} AS status, c.created_at, c.device_id,
               c.result_code, c.attempt_count, c.max_attempts, c.correlation_id,
               NULL::int AS total, NULL::int AS succeeded, NULL::int AS failed, NULL::int AS running, NULL::int AS max_concurrency,
               (c.device_id IN (SELECT id FROM names) OR strpos(lower(c.result_message),lower(@search))>0
                OR strpos(lower(c.result_code),lower(@search))>0 OR strpos(lower(c.correlation_id),lower(@search))>0) AS extra_match
        FROM device_commands c
        WHERE c.tenant_id=@tenant AND (@device IS NULL OR c.device_id=@device) AND (@profile IS NULL OR c.profile_id=@profile)
          AND NOT c.device_id=ANY(@denied_devices) AND NOT c.id=ANY(@denied_records)
          AND (@start IS NULL OR c.created_at>=@start) AND (@finish IS NULL OR c.created_at<=@finish)
        """;

    private const string Batches = """
        SELECT b.id, b.command_type,
               CASE WHEN count(*) FILTER (WHERE c.status<10)=0 THEN
                    CASE WHEN count(*) FILTER (WHERE c.status BETWEEN 11 AND 14)>0 THEN 'CompletedWithFailures' ELSE 'Completed' END
                    WHEN b.cancellation_requested THEN 'Cancelling' ELSE 'Running' END AS status,
               b.created_at, NULL::uuid AS device_id, NULL::text AS result_code, NULL::int AS attempt_count,
               NULL::int AS max_attempts, NULL::text AS correlation_id, count(*)::int AS total,
               (count(*) FILTER (WHERE c.status=10))::int AS succeeded,
               (count(*) FILTER (WHERE c.status BETWEEN 11 AND 14))::int AS failed,
               (count(*) FILTER (WHERE c.status BETWEEN 2 AND 5))::int AS running, b.max_concurrency,
               bool_or(c.device_id IN (SELECT id FROM names)) AS extra_match
        FROM batch_command_tasks b JOIN device_commands c ON c.tenant_id=b.tenant_id AND c.id=ANY(b.command_ids)
        WHERE b.tenant_id=@tenant AND NOT b.id=ANY(@denied_records)
          AND (@start IS NULL OR b.created_at>=@start) AND (@finish IS NULL OR b.created_at<=@finish)
        GROUP BY b.id
        HAVING NOT bool_or(c.device_id=ANY(@denied_devices))
           AND bool_or((@device IS NULL OR c.device_id=@device) AND (@profile IS NULL OR c.profile_id=@profile))
        """;

    public async ValueTask<CommandHistoryPage> QueryAsync(CommandHistoryQuery query, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand($"""
            WITH names AS (SELECT id FROM devices WHERE tenant_id=@tenant AND @search<>''
                AND (strpos(lower(name),lower(@search))>0 OR strpos(lower(external_id),lower(@search))>0)), records AS ({(query.Batches ? Batches : Commands)}), matched AS (
                SELECT * FROM records WHERE (@status='' OR status=@status)
                  AND (@search='' OR extra_match OR strpos(lower(command_type),lower(@search))>0
                       OR strpos(lower(id::text),lower(@search))>0 OR strpos(lower(status),lower(@search))>0)
            )
            SELECT totals.*, p.id,p.command_type,p.status,p.created_at,p.device_id,p.result_code,p.attempt_count,p.max_attempts,
                   p.correlation_id,p.total,p.succeeded,p.failed,p.running,p.max_concurrency
            FROM (SELECT count(*)::int,
                  (count(*) FILTER (WHERE status IN ('Running','Cancelling','Accepted','Dispatching','Sent','DeviceAcknowledged','Verifying')))::int,
                  (count(*) FILTER (WHERE status IN ('Succeeded','Completed')))::int,
                  (count(*) FILTER (WHERE status IN ('Failed','Rejected','TimedOut','Expired','CompletedWithFailures')))::int FROM matched) totals
            LEFT JOIN (SELECT * FROM matched ORDER BY created_at DESC,id LIMIT @size OFFSET @offset) p ON true
            ORDER BY p.created_at DESC,p.id
            """, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue("tenant", query.TenantId);
        command.Parameters.AddWithValue("device", NpgsqlDbType.Uuid, (object?)query.DeviceId ?? DBNull.Value);
        command.Parameters.AddWithValue("profile", NpgsqlDbType.Uuid, (object?)query.ProfileId ?? DBNull.Value);
        command.Parameters.AddWithValue("start", NpgsqlDbType.TimestampTz, (object?)query.From?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("finish", NpgsqlDbType.TimestampTz, (object?)query.To?.ToUniversalTime() ?? DBNull.Value);
        command.Parameters.AddWithValue("status", query.Status);
        command.Parameters.AddWithValue("search", query.Search);
        command.Parameters.AddWithValue("denied_devices", query.DeniedDevices.ToArray());
        command.Parameters.AddWithValue("denied_records", query.DeniedRecords.ToArray());
        command.Parameters.AddWithValue("size", query.PageSize);
        command.Parameters.AddWithValue("offset", (query.Page - 1) * query.PageSize);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        var rows = new List<CommandHistoryRow>();
        var result = new CommandHistoryPage(rows, reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3));
        int? Number(int column) => reader.IsDBNull(column) ? null : reader.GetInt32(column);
        do
        {
            if (reader.IsDBNull(4)) break;
            rows.Add(new(reader.GetGuid(4), reader.GetString(5), reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.IsDBNull(9) ? null : reader.GetString(9), Number(10), Number(11),
                reader.IsDBNull(12) ? null : reader.GetString(12), Number(13), Number(14), Number(15), Number(16), Number(17)));
        } while (await reader.ReadAsync(ct));
        return result;
    }
}
