using System.Text.Json;
using IoTPlatform.Modules.Commands;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlCommandObservationStore(PostgreSqlOptions options) : ICommandObservationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Columns = "id,tenant_id,command_id,command::text,status,attempt_count,created_at,next_attempt_at,processed_at,last_error,revision";
    internal const string InsertSql = "INSERT INTO command_observation_outbox (id,tenant_id,command_id,command,status,attempt_count,created_at,next_attempt_at,processed_at,last_error,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11) ON CONFLICT (id) DO NOTHING;";

    public async ValueTask EnqueueAsync(CommandObservation item, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(InsertSql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, item);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<CommandObservation>> ClaimDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"WITH due AS (SELECT id FROM command_observation_outbox WHERE status=1 AND next_attempt_at<=$1 ORDER BY next_attempt_at,id FOR UPDATE SKIP LOCKED LIMIT $2) UPDATE command_observation_outbox o SET next_attempt_at=$1 + interval '2 minutes' FROM due WHERE o.id=due.id RETURNING {QualifyColumns()};", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(Math.Clamp(limit, 1, 1_000));
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<bool> TryUpdateAsync(CommandObservation item, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("UPDATE command_observation_outbox SET status=$5,attempt_count=$6,next_attempt_at=$8,processed_at=$9,last_error=$10,revision=$11 WHERE id=$1 AND revision=$12;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, item);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<int> DeleteProcessedBeforeAsync(DateTimeOffset cutoff, int batchSize, CancellationToken cancellationToken = default)
    {
        if (batchSize is < 1 or > 100_000) throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM command_observation_outbox WHERE ctid IN (SELECT ctid FROM command_observation_outbox WHERE status=2 AND processed_at<$1 LIMIT $2);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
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

    private static async ValueTask<IReadOnlyList<CommandObservation>> ReadManyAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<CommandObservation>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var deviceCommand = JsonSerializer.Deserialize<DeviceCommand>(reader.GetString(3), JsonOptions)
                ?? throw new InvalidOperationException("Command observation contains an invalid command.");
            result.Add(new CommandObservation(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), deviceCommand,
                (CommandObservationStatus)reader.GetInt16(4), reader.GetInt32(5),
                reader.GetFieldValue<DateTimeOffset>(6), reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
                reader.IsDBNull(9) ? null : reader.GetString(9), reader.GetInt64(10)));
        }
        return result;
    }

    internal static void AddParameters(NpgsqlCommand command, CommandObservation item)
    {
        command.Parameters.AddWithValue(item.Id);
        command.Parameters.AddWithValue(item.TenantId);
        command.Parameters.AddWithValue(item.CommandId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(item.Command, JsonOptions) });
        command.Parameters.AddWithValue((short)item.Status);
        command.Parameters.AddWithValue(item.AttemptCount);
        command.Parameters.AddWithValue(item.CreatedAt);
        command.Parameters.AddWithValue(item.NextAttemptAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)item.ProcessedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)item.LastError ?? DBNull.Value });
        command.Parameters.AddWithValue(item.Revision);
    }

    private static string QualifyColumns() => string.Join(',', Columns.Split(',').Select(column =>
        "o." + column.Replace("::text", string.Empty, StringComparison.Ordinal)
        + (column.EndsWith("::text", StringComparison.Ordinal) ? "::text" : string.Empty)));
}
