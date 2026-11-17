using System.Text.Json;
using IoTPlatform.BuildingBlocks.Contracts.Telemetry;
using IoTPlatform.Modules.Telemetry;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlTelemetryObservationStore(PostgreSqlOptions options) : ITelemetryObservationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Columns = "id,tenant_id,message_id,message::text,receipt::text,status,attempt_count,created_at,next_attempt_at,processed_at,last_error,revision";

    public async ValueTask EnqueueAsync(TelemetryObservation observation, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO telemetry_observation_outbox (id,tenant_id,message_id,message,receipt,status,attempt_count,created_at,next_attempt_at,processed_at,last_error,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) ON CONFLICT (tenant_id,message_id) DO NOTHING;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, observation);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<TelemetryObservation>> ClaimDueAsync(
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"WITH due AS (SELECT id FROM telemetry_observation_outbox WHERE status=1 AND next_attempt_at<=$1 ORDER BY next_attempt_at,id FOR UPDATE SKIP LOCKED LIMIT $2) UPDATE telemetry_observation_outbox o SET next_attempt_at=$1 + interval '2 minutes' FROM due WHERE o.id=due.id RETURNING {QualifyColumns()};",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(Math.Clamp(limit, 1, 1_000));
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<bool> TryUpdateAsync(
        TelemetryObservation observation,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE telemetry_observation_outbox SET status=$6,attempt_count=$7,next_attempt_at=$9,processed_at=$10,last_error=$11,revision=$12 WHERE id=$1 AND revision=$13;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, observation);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<int> DeleteProcessedBeforeAsync(
        DateTimeOffset cutoff,
        int batchSize,
        CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "DELETE FROM telemetry_observation_outbox WHERE ctid IN (SELECT ctid FROM telemetry_observation_outbox WHERE status=2 AND processed_at<$1 LIMIT $2);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(cutoff);
        command.Parameters.AddWithValue(batchSize);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async ValueTask<IReadOnlyList<TelemetryObservation>> ReadManyAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<TelemetryObservation>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var message = JsonSerializer.Deserialize<DeviceMessageEnvelope>(reader.GetString(3), JsonOptions)
                ?? throw new InvalidOperationException("Telemetry observation contains an invalid message.");
            var receipt = JsonSerializer.Deserialize<IngestionReceipt>(reader.GetString(4), JsonOptions)
                ?? throw new InvalidOperationException("Telemetry observation contains an invalid receipt.");
            result.Add(new TelemetryObservation(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), message, receipt,
                (TelemetryObservationStatus)reader.GetInt16(5), reader.GetInt32(6),
                reader.GetFieldValue<DateTimeOffset>(7), reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetInt64(11)));
        }
        return result;
    }

    private static void Add(NpgsqlCommand command, TelemetryObservation observation)
    {
        command.Parameters.AddWithValue(observation.Id);
        command.Parameters.AddWithValue(observation.TenantId);
        command.Parameters.AddWithValue(observation.MessageId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(observation.Message, JsonOptions) });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(observation.Receipt, JsonOptions) });
        command.Parameters.AddWithValue((short)observation.Status);
        command.Parameters.AddWithValue(observation.AttemptCount);
        command.Parameters.AddWithValue(observation.CreatedAt);
        command.Parameters.AddWithValue(observation.NextAttemptAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)observation.ProcessedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)observation.LastError ?? DBNull.Value });
        command.Parameters.AddWithValue(observation.Revision);
    }

    private static string QualifyColumns() => string.Join(',', Columns.Split(',').Select(column =>
        "o." + column.Replace("::text", string.Empty, StringComparison.Ordinal)
        + (column.EndsWith("::text", StringComparison.Ordinal) ? "::text" : string.Empty)));
}
