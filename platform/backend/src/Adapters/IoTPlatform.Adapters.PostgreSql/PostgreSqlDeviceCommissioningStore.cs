using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlDeviceCommissioningStore(PostgreSqlOptions options) : IDeviceCommissioningStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask AddAsync(
        DeviceCommissioningRun run,
        int tenantActiveLimit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var tenantLock = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended($1::text, 0));", connection, transaction))
        {
            tenantLock.Parameters.AddWithValue(run.TenantId);
            await tenantLock.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var capacity = new NpgsqlCommand(
            """
            SELECT count(*), count(*) FILTER (WHERE device_id=$2)
            FROM device_commissioning_runs
            WHERE tenant_id=$1 AND status IN (1,2) AND expires_at>$3;
            """, connection, transaction))
        {
            capacity.Parameters.AddWithValue(run.TenantId);
            capacity.Parameters.AddWithValue(run.DeviceId);
            capacity.Parameters.AddWithValue(run.CreatedAt);
            await using var reader = await capacity.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            var activeCount = reader.GetInt64(0);
            var deviceCount = reader.GetInt64(1);
            await reader.DisposeAsync();
            if (deviceCount > 0)
                throw new DomainRuleException("commissioning.device_run_exists", "该设备已有排队或执行中的现场调试任务。");
            if (activeCount >= tenantActiveLimit)
                throw new DomainRuleException("commissioning.tenant_capacity_reached", $"每个租户最多同时运行 {tenantActiveLimit} 个现场调试任务。");
        }
        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO device_commissioning_runs
                (id,tenant_id,device_id,created_by,assigned_gateway_id,status,point_ids,
                 command_type,command_parameters,command_id,cancellation_requested,
                 created_at,expires_at,purge_at,started_at,ended_at,stages,error_code,error_message,revision)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20);
            """, connection, transaction);
        AddParameters(insert, run);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<DeviceCommissioningRun?> FindAsync(
        Guid tenantId,
        Guid runId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            Select + " WHERE tenant_id=$1 AND id=$2 AND purge_at>$3;", connection);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(runId);
        command.Parameters.AddWithValue(now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<DeviceCommissioningRun>> ListAsync(
        Guid tenantId,
        int limit,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            Select + " WHERE tenant_id=$1 AND purge_at>$2 ORDER BY created_at DESC LIMIT $3;", connection);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DeviceCommissioningRun>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(Read(reader));
        return result;
    }

    public async ValueTask<DeviceCommissioningRun?> TryClaimNextAsync(
        string gatewayId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            WITH candidate AS (
                SELECT id FROM device_commissioning_runs
                WHERE assigned_gateway_id=$1 AND status=1 AND expires_at>$2
                ORDER BY created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            UPDATE device_commissioning_runs r
            SET status=2,started_at=COALESCE(started_at,$2),revision=revision+1
            FROM candidate
            WHERE r.id=candidate.id
            RETURNING r.id,r.tenant_id,r.device_id,r.created_by,r.assigned_gateway_id,r.status,r.point_ids,
                r.command_type,r.command_parameters::text,r.command_id,r.cancellation_requested,
                r.created_at,r.expires_at,r.purge_at,r.started_at,r.ended_at,r.stages::text,
                r.error_code,r.error_message,r.revision;
            """, connection);
        command.Parameters.AddWithValue(gatewayId);
        command.Parameters.AddWithValue(now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<DeviceCommissioningRun> SaveAsync(
        DeviceCommissioningRun run,
        string gatewayId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE device_commissioning_runs
            SET status=$3,command_id=$4,cancellation_requested=cancellation_requested OR $5,
                started_at=$6,ended_at=$7,stages=$8,error_code=$9,error_message=$10,revision=revision+1
            WHERE tenant_id=$1 AND id=$2 AND assigned_gateway_id=$11 AND status IN (1,2)
            RETURNING id,tenant_id,device_id,created_by,assigned_gateway_id,status,point_ids,
                command_type,command_parameters::text,command_id,cancellation_requested,
                created_at,expires_at,purge_at,started_at,ended_at,stages::text,error_code,error_message,revision;
            """, connection);
        command.Parameters.AddWithValue(run.TenantId);
        command.Parameters.AddWithValue(run.Id);
        command.Parameters.AddWithValue((short)run.Status);
        command.Parameters.AddWithValue((object?)run.CommandId ?? DBNull.Value);
        command.Parameters.AddWithValue(run.CancellationRequested);
        command.Parameters.AddWithValue((object?)run.StartedAt ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)run.EndedAt ?? DBNull.Value);
        AddJson(command, run.Stages);
        command.Parameters.AddWithValue((object?)run.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)run.ErrorMessage ?? DBNull.Value);
        command.Parameters.AddWithValue(gatewayId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new ResourceNotFoundException("commissioning.run_not_found", "现场调试记录不存在、不属于当前 Gateway 或已经结束。");
        return Read(reader);
    }

    public async ValueTask<DeviceCommissioningRun> RequestCancellationAsync(
        Guid tenantId,
        Guid runId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        DeviceCommissioningRun? run;
        await using (var select = new NpgsqlCommand(
            Select + " WHERE tenant_id=$1 AND id=$2 AND purge_at>$3 FOR UPDATE;", connection, transaction))
        {
            select.Parameters.AddWithValue(tenantId);
            select.Parameters.AddWithValue(runId);
            select.Parameters.AddWithValue(now);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            run = await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
        }
        if (run is null)
            throw new ResourceNotFoundException("commissioning.run_not_found", "现场调试记录不存在或已超过保留期。");
        if (run.IsTerminal)
        {
            await transaction.CommitAsync(cancellationToken);
            return run;
        }
        var updated = run.Status == DeviceCommissioningStatus.Queued
            ? run.Cancel(now)
            : run with { CancellationRequested = true, Revision = run.Revision + 1 };
        await using var update = BuildFullUpdate(connection, transaction, updated);
        await update.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return updated;
    }

    public async ValueTask<int> ExpireAndPurgeAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var expired = new List<DeviceCommissioningRun>();
        await using (var select = new NpgsqlCommand(
            Select + " WHERE status IN (1,2) AND expires_at<=$1 FOR UPDATE;", connection, transaction))
        {
            select.Parameters.AddWithValue(now);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) expired.Add(Read(reader));
        }
        foreach (var run in expired)
        {
            var stage = run.Stages.FirstOrDefault(item => item.Status == DeviceCommissioningStageStatus.Running)
                ?? run.Stages.FirstOrDefault(item => item.Status == DeviceCommissioningStageStatus.Pending)
                ?? run.Stages.Last();
            var failed = run.Fail(
                stage.Kind, now, "commissioning.expired", "现场调试超过允许时长。",
                "检查设备网络与协议参数后重新运行；如设备响应较慢，可选择更长的调试时限。");
            await using var update = BuildFullUpdate(connection, transaction, failed);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        int deleted;
        await using (var purge = new NpgsqlCommand(
            "DELETE FROM device_commissioning_runs WHERE purge_at<=$1;", connection, transaction))
        {
            purge.Parameters.AddWithValue(now);
            deleted = await purge.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    private static NpgsqlCommand BuildFullUpdate(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DeviceCommissioningRun run)
    {
        var command = new NpgsqlCommand(
            """
            UPDATE device_commissioning_runs
            SET status=$2,command_id=$3,cancellation_requested=$4,started_at=$5,ended_at=$6,
                stages=$7,error_code=$8,error_message=$9,revision=$10
            WHERE id=$1;
            """, connection, transaction);
        command.Parameters.AddWithValue(run.Id);
        command.Parameters.AddWithValue((short)run.Status);
        command.Parameters.AddWithValue((object?)run.CommandId ?? DBNull.Value);
        command.Parameters.AddWithValue(run.CancellationRequested);
        command.Parameters.AddWithValue((object?)run.StartedAt ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)run.EndedAt ?? DBNull.Value);
        AddJson(command, run.Stages);
        command.Parameters.AddWithValue((object?)run.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)run.ErrorMessage ?? DBNull.Value);
        command.Parameters.AddWithValue(run.Revision);
        return command;
    }

    private const string Select =
        "SELECT id,tenant_id,device_id,created_by,assigned_gateway_id,status,point_ids," +
        "command_type,command_parameters::text,command_id,cancellation_requested," +
        "created_at,expires_at,purge_at,started_at,ended_at,stages::text,error_code,error_message,revision FROM device_commissioning_runs";

    private static DeviceCommissioningRun Read(NpgsqlDataReader reader)
    {
        var command = reader.IsDBNull(7)
            ? null
            : new DeviceCommissioningCommand(reader.GetString(7), reader.GetString(8));
        return new DeviceCommissioningRun(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
            (DeviceCommissioningStatus)reader.GetInt16(5), reader.GetFieldValue<string[]>(6), command,
            reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.GetBoolean(10),
            reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12),
            reader.GetFieldValue<DateTimeOffset>(13),
            reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
            reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15),
            JsonSerializer.Deserialize<DeviceCommissioningStage[]>(reader.GetString(16), JsonOptions) ?? [],
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18), reader.GetInt64(19));
    }

    private static void AddParameters(NpgsqlCommand command, DeviceCommissioningRun run)
    {
        command.Parameters.AddWithValue(run.Id);
        command.Parameters.AddWithValue(run.TenantId);
        command.Parameters.AddWithValue(run.DeviceId);
        command.Parameters.AddWithValue(run.CreatedBy);
        command.Parameters.AddWithValue(run.AssignedGatewayId);
        command.Parameters.AddWithValue((short)run.Status);
        command.Parameters.AddWithValue(run.PointIds.ToArray());
        command.Parameters.AddWithValue((object?)run.Command?.CommandType ?? DBNull.Value);
        AddJsonText(command, run.Command?.ParametersJson);
        command.Parameters.AddWithValue((object?)run.CommandId ?? DBNull.Value);
        command.Parameters.AddWithValue(run.CancellationRequested);
        command.Parameters.AddWithValue(run.CreatedAt);
        command.Parameters.AddWithValue(run.ExpiresAt);
        command.Parameters.AddWithValue(run.PurgeAt);
        command.Parameters.AddWithValue((object?)run.StartedAt ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)run.EndedAt ?? DBNull.Value);
        AddJson(command, run.Stages);
        command.Parameters.AddWithValue((object?)run.ErrorCode ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)run.ErrorMessage ?? DBNull.Value);
        command.Parameters.AddWithValue(run.Revision);
    }

    private static void AddJson(NpgsqlCommand command, object value) => command.Parameters.Add(new NpgsqlParameter
    {
        NpgsqlDbType = NpgsqlDbType.Jsonb,
        Value = JsonSerializer.Serialize(value, JsonOptions),
    });

    private static void AddJsonText(NpgsqlCommand command, string? value) => command.Parameters.Add(new NpgsqlParameter
    {
        NpgsqlDbType = NpgsqlDbType.Jsonb,
        Value = value is null ? DBNull.Value : value,
    });

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
