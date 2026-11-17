using System.Text.Json;
using System.Text;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Commands;
using IoTPlatform.Modules.Products;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlCommandStore(PostgreSqlOptions options) : ICommandStore
{
    private const string Columns = "id, tenant_id, device_id, profile_id, command_type, parameters_json::text, success_criterion, is_idempotent, is_retryable, readback_expression, status, output_json::text, result_code, result_message, idempotency_key, correlation_id, attempt_count, max_attempts, created_at, deadline, dispatched_at, completed_at, revision";
    internal const string UpdateSql =
        """
        UPDATE device_commands SET
            status=$11, output_json=$12, result_code=$13, result_message=$14,
            attempt_count=$17, max_attempts=$18, dispatched_at=$21, completed_at=$22, revision=$23
        WHERE id=$1 AND tenant_id=$2 AND revision=$24;
        """;

    public ValueTask<DeviceCommand?> FindAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default) =>
        FindOneAsync($"SELECT {Columns} FROM device_commands WHERE tenant_id=$1 AND id=$2;", tenantId, commandId, cancellationToken);

    public async ValueTask<DeviceCommand?> FindByIdempotencyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM device_commands WHERE tenant_id=$1 AND idempotency_key=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask AddAsync(DeviceCommand value, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO device_commands
                (id, tenant_id, device_id, profile_id, command_type, parameters_json, success_criterion,
                 is_idempotent, is_retryable, readback_expression, status, output_json, result_code,
                 result_message, idempotency_key, correlation_id, attempt_count, max_attempts, created_at,
                 deadline, dispatched_at, completed_at, revision)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23);
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, value);
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("command.idempotency_conflict", "Idempotency-Key already exists.");
        }
    }

    public async ValueTask<bool> TryUpdateAsync(DeviceCommand value, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(UpdateSql, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, value);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<IReadOnlyList<DeviceCommand>> ListDispatchableAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM device_commands WHERE status=1 ORDER BY CASE WHEN deadline < $1 THEN 0 ELSE 1 END, created_at LIMIT $2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(limit);
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DeviceCommand>> ListDispatchableForDevicesAsync(DateTimeOffset now, int limit, IReadOnlySet<Guid> deviceIds, CancellationToken cancellationToken = default)
    {
        if (deviceIds.Count == 0) return [];
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM device_commands WHERE status=1 AND device_id=ANY($3) ORDER BY CASE WHEN deadline < $1 THEN 0 ELSE 1 END, created_at LIMIT $2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now); command.Parameters.AddWithValue(limit); command.Parameters.AddWithValue(deviceIds.ToArray());
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DeviceCommand>> ListAwaitingDeadlineAsync(
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM device_commands WHERE status IN (1,2,3,4,5) AND deadline <= $1 ORDER BY deadline LIMIT $2;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(limit);
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DeviceCommand>> ListByIdsAsync(Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default)
    {
        if (ids.Count == 0) return [];
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM device_commands WHERE tenant_id=$1 AND id=ANY($2) ORDER BY array_position($2, id);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(ids.ToArray());
        return await ReadManyAsync(command, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DeviceCommand>> ListAsync(
        Guid tenantId,
        Guid? deviceId,
        DeviceCommandStatus? status,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var sql = new StringBuilder($"SELECT {Columns} FROM device_commands WHERE tenant_id=$1");
        await using var command = new NpgsqlCommand { Connection = connection, CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        if (deviceId is not null)
        {
            sql.Append($" AND device_id=${command.Parameters.Count + 1}");
            command.Parameters.AddWithValue(deviceId.Value);
        }
        if (status is not null)
        {
            sql.Append($" AND status=${command.Parameters.Count + 1}");
            command.Parameters.AddWithValue((short)status.Value);
        }
        sql.Append($" ORDER BY created_at DESC LIMIT ${command.Parameters.Count + 1};");
        command.Parameters.AddWithValue(limit);
        command.CommandText = sql.ToString();
        return await ReadManyAsync(command, cancellationToken);
    }

    private async ValueTask<DeviceCommand?> FindOneAsync(string sql, Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static async ValueTask<IReadOnlyList<DeviceCommand>> ReadManyAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<DeviceCommand>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static DeviceCommand Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4),
        ParseElement(reader.GetString(5)), (CommandSuccessCriterion)reader.GetInt16(6), reader.GetBoolean(7), reader.GetBoolean(8),
        reader.IsDBNull(9) ? null : reader.GetString(9), (DeviceCommandStatus)reader.GetInt16(10), ParseMap(reader.GetString(11)),
        reader.IsDBNull(12) ? null : reader.GetString(12), reader.IsDBNull(13) ? null : reader.GetString(13),
        reader.GetString(14), reader.GetString(15), reader.GetInt32(16), reader.GetInt32(17),
        reader.GetFieldValue<DateTimeOffset>(18), reader.GetFieldValue<DateTimeOffset>(19),
        reader.IsDBNull(20) ? null : reader.GetFieldValue<DateTimeOffset>(20),
        reader.IsDBNull(21) ? null : reader.GetFieldValue<DateTimeOffset>(21), reader.GetInt64(22));

    internal static void AddParameters(NpgsqlCommand command, DeviceCommand value)
    {
        command.Parameters.AddWithValue(value.Id);
        command.Parameters.AddWithValue(value.TenantId);
        command.Parameters.AddWithValue(value.DeviceId);
        command.Parameters.AddWithValue(value.ProfileId);
        command.Parameters.AddWithValue(value.CommandType);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = value.Parameters.GetRawText() });
        command.Parameters.AddWithValue((short)value.SuccessCriterion);
        command.Parameters.AddWithValue(value.Idempotent);
        command.Parameters.AddWithValue(value.Retryable);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value.ReadbackExpression ?? DBNull.Value });
        command.Parameters.AddWithValue((short)value.Status);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(value.Output) });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)value.ResultCode ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value.ResultMessage ?? DBNull.Value });
        command.Parameters.AddWithValue(value.IdempotencyKey);
        command.Parameters.AddWithValue(value.CorrelationId);
        command.Parameters.AddWithValue(value.AttemptCount);
        command.Parameters.AddWithValue(value.MaxAttempts);
        command.Parameters.AddWithValue(value.CreatedAt);
        command.Parameters.AddWithValue(value.Deadline);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)value.DispatchedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)value.CompletedAt ?? DBNull.Value });
        command.Parameters.AddWithValue(value.Revision);
    }

    private static JsonElement ParseElement(string json) => JsonDocument.Parse(json).RootElement.Clone();
    private static IReadOnlyDictionary<string, JsonElement> ParseMap(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) ?? new Dictionary<string, JsonElement>();
}

public sealed class PostgreSqlCommandStateCommitter(
    PostgreSqlOptions options,
    TimeProvider timeProvider) : ICommandStateCommitter
{
    public async ValueTask<bool> TryCommitAsync(
        DeviceCommand command,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var update = new NpgsqlCommand(PostgreSqlCommandStore.UpdateSql, connection, transaction)
        {
            CommandTimeout = options.CommandTimeoutSeconds
        };
        PostgreSqlCommandStore.AddParameters(update, command);
        update.Parameters.AddWithValue(expectedRevision);
        if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var observation = CommandOutboxObserver.Create(command, timeProvider.GetUtcNow());
        await using var insert = new NpgsqlCommand(PostgreSqlCommandObservationStore.InsertSql, connection, transaction)
        {
            CommandTimeout = options.CommandTimeoutSeconds
        };
        PostgreSqlCommandObservationStore.AddParameters(insert, observation);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}

public sealed class PostgreSqlBatchCommandStore(PostgreSqlOptions options) : IBatchCommandStore
{
    private const string Columns = "id,tenant_id,command_type,max_concurrency,command_ids,created_at,cancellation_requested,completed_at,idempotency_key";

    public async ValueTask AddAsync(BatchCommandTask task, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO batch_command_tasks (id, tenant_id, command_type, max_concurrency, command_ids, created_at, cancellation_requested, completed_at, idempotency_key) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, task);
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("batch.idempotency_conflict", "Batch Idempotency-Key already exists.");
        }
    }

    public async ValueTask<BatchCommandTask?> FindAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM batch_command_tasks WHERE tenant_id=$1 AND id=$2;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(taskId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<BatchCommandTask?> FindByIdempotencyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM batch_command_tasks WHERE tenant_id=$1 AND idempotency_key=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(idempotencyKey);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask UpdateAsync(BatchCommandTask task, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE batch_command_tasks SET cancellation_requested=$7, completed_at=$8 WHERE id=$1 AND tenant_id=$2;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, task);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<BatchCommandTask?> FindContainingCommandAsync(Guid tenantId, Guid commandId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM batch_command_tasks WHERE tenant_id=$1 AND command_ids @> ARRAY[$2]::uuid[] ORDER BY created_at DESC LIMIT 1;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(commandId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<BatchCommandTask>> ListAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM batch_command_tasks WHERE tenant_id=$1 ORDER BY created_at DESC LIMIT $2;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<BatchCommandTask>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    private static BatchCommandTask Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3),
        reader.GetFieldValue<Guid[]>(4), reader.GetFieldValue<DateTimeOffset>(5), reader.GetBoolean(6),
        reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7), reader.GetString(8));

    private static void AddParameters(NpgsqlCommand command, BatchCommandTask task)
    {
        command.Parameters.AddWithValue(task.Id);
        command.Parameters.AddWithValue(task.TenantId);
        command.Parameters.AddWithValue(task.CommandType);
        command.Parameters.AddWithValue(task.MaxConcurrency);
        command.Parameters.AddWithValue(task.CommandIds.ToArray());
        command.Parameters.AddWithValue(task.CreatedAt);
        command.Parameters.AddWithValue(task.CancellationRequested);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)task.CompletedAt ?? DBNull.Value });
        command.Parameters.AddWithValue(task.IdempotencyKey);
    }
}
