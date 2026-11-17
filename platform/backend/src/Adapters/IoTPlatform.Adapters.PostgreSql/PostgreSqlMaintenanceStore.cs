using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Maintenance;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlMaintenanceStore(PostgreSqlOptions options) : IMaintenanceStore
{
    private const string FirmwareColumns = "id,tenant_id,product_profile_id,name,version,download_uri,sha256,size_bytes,created_at";
    private const string TaskColumns = "id,tenant_id,kind,name,firmware_package_id,device_ids,command_type,parameters::text,max_concurrency,idempotency_key,command_batch_id,status,created_at,submitted_at,revision";

    public async ValueTask AddFirmwareAsync(FirmwarePackage package, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"INSERT INTO firmware_packages ({FirmwareColumns}) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(package.Id); command.Parameters.AddWithValue(package.TenantId); command.Parameters.AddWithValue(package.ProductProfileId);
        command.Parameters.AddWithValue(package.Name); command.Parameters.AddWithValue(package.Version); command.Parameters.AddWithValue(package.DownloadUri.AbsoluteUri);
        command.Parameters.AddWithValue(package.Sha256); command.Parameters.AddWithValue(package.SizeBytes); command.Parameters.AddWithValue(package.CreatedAt);
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        { throw new DomainRuleException("maintenance.firmware_version_duplicate", "该产品模型的固件版本已存在。"); }
    }

    public ValueTask<FirmwarePackage?> FindFirmwareAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        FindFirmwareInternalAsync(tenantId, id, cancellationToken);

    public async ValueTask<IReadOnlyList<FirmwarePackage>> ListFirmwareAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {FirmwareColumns} FROM firmware_packages WHERE tenant_id=$1 ORDER BY created_at DESC;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<FirmwarePackage>(); while (await reader.ReadAsync(cancellationToken)) values.Add(ReadFirmware(reader)); return values;
    }

    public async ValueTask AddTaskAsync(MaintenanceTask task, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO maintenance_tasks (id,tenant_id,kind,name,firmware_package_id,device_ids,command_type,parameters,max_concurrency,idempotency_key,command_batch_id,status,created_at,submitted_at,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddTaskParameters(command, task); await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public ValueTask<MaintenanceTask?> FindTaskAsync(Guid tenantId, Guid id, CancellationToken cancellationToken = default) =>
        FindTaskInternalAsync(tenantId, id, cancellationToken);

    public async ValueTask<IReadOnlyList<MaintenanceTask>> ListTasksAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {TaskColumns} FROM maintenance_tasks WHERE tenant_id=$1 ORDER BY created_at DESC;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<MaintenanceTask>(); while (await reader.ReadAsync(cancellationToken)) values.Add(ReadTask(reader)); return values;
    }

    public async ValueTask UpdateTaskAsync(MaintenanceTask task, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE maintenance_tasks SET command_batch_id=$11,status=$12,submitted_at=$14,revision=$15 WHERE tenant_id=$2 AND id=$1 AND revision=$16;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddTaskParameters(command, task); command.Parameters.AddWithValue(expectedRevision);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) throw new DomainRuleException("maintenance.task_revision_conflict", "运维任务已被其他操作修改。");
    }

    private async ValueTask<FirmwarePackage?> FindFirmwareInternalAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {FirmwareColumns} FROM firmware_packages WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId); command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken); return await reader.ReadAsync(cancellationToken) ? ReadFirmware(reader) : null;
    }

    private async ValueTask<MaintenanceTask?> FindTaskInternalAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {TaskColumns} FROM maintenance_tasks WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId); command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken); return await reader.ReadAsync(cancellationToken) ? ReadTask(reader) : null;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    { var connection = new NpgsqlConnection(options.ConnectionString); await connection.OpenAsync(cancellationToken); return connection; }

    private static FirmwarePackage ReadFirmware(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), new Uri(reader.GetString(5)), reader.GetString(6), reader.GetInt64(7), reader.GetFieldValue<DateTimeOffset>(8));

    private static MaintenanceTask ReadTask(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), (MaintenanceTaskKind)reader.GetInt16(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetGuid(4),
        reader.GetFieldValue<Guid[]>(5), reader.GetString(6), JsonDocument.Parse(reader.GetString(7)).RootElement.Clone(), reader.GetInt32(8), reader.GetString(9),
        reader.IsDBNull(10) ? null : reader.GetGuid(10), (MaintenanceTaskStatus)reader.GetInt16(11), reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13), reader.GetInt64(14));

    private static void AddTaskParameters(NpgsqlCommand command, MaintenanceTask task)
    {
        command.Parameters.AddWithValue(task.Id); command.Parameters.AddWithValue(task.TenantId); command.Parameters.AddWithValue((short)task.Kind); command.Parameters.AddWithValue(task.Name);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)task.FirmwarePackageId ?? DBNull.Value });
        command.Parameters.AddWithValue(task.DeviceIds.ToArray()); command.Parameters.AddWithValue(task.CommandType);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = task.Parameters.GetRawText() });
        command.Parameters.AddWithValue(task.MaxConcurrency); command.Parameters.AddWithValue(task.IdempotencyKey);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)task.CommandBatchId ?? DBNull.Value });
        command.Parameters.AddWithValue((short)task.Status); command.Parameters.AddWithValue(task.CreatedAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)task.SubmittedAt ?? DBNull.Value });
        command.Parameters.AddWithValue(task.Revision);
    }
}
