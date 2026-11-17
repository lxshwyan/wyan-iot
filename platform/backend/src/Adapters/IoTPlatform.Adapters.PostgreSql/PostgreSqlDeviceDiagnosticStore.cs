using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Diagnostics;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlDeviceDiagnosticStore(PostgreSqlOptions options) : IDeviceDiagnosticStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask AddAsync(
        DeviceDiagnosticSession session,
        int tenantActiveLimit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var tenantLock = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended($1::text, 0));", connection, transaction))
        {
            tenantLock.Parameters.AddWithValue(session.TenantId);
            await tenantLock.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var capacity = new NpgsqlCommand(
            """
            SELECT count(*), count(*) FILTER (WHERE device_id=$2)
            FROM device_diagnostic_sessions
            WHERE tenant_id=$1 AND status=1 AND expires_at>$3;
            """, connection, transaction))
        {
            capacity.Parameters.AddWithValue(session.TenantId);
            capacity.Parameters.AddWithValue(session.DeviceId);
            capacity.Parameters.AddWithValue(session.CreatedAt);
            await using var reader = await capacity.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            var activeCount = reader.GetInt64(0);
            var deviceCount = reader.GetInt64(1);
            await reader.DisposeAsync();
            if (deviceCount > 0)
                throw new DomainRuleException("diagnostics.device_session_exists", "该设备已有进行中的诊断会话。");
            if (activeCount >= tenantActiveLimit)
                throw new DomainRuleException("diagnostics.tenant_capacity_reached", $"每个租户最多同时运行 {tenantActiveLimit} 个诊断会话。");
        }

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO device_diagnostic_sessions
                (id,tenant_id,device_id,created_by,status,created_at,expires_at,purge_at,ended_at,max_entries,entry_count)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11);
            """, connection, transaction);
        AddSessionParameters(insert, session);
        await insert.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async ValueTask<DeviceDiagnosticSession?> FindAsync(
        Guid tenantId,
        Guid sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            SessionSelect + " WHERE tenant_id=$1 AND id=$2 AND purge_at>$3;", connection);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(sessionId);
        command.Parameters.AddWithValue(now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadSession(reader) : null;
    }

    public async ValueTask<IReadOnlyList<DeviceDiagnosticSession>> ListAsync(
        Guid tenantId,
        int limit,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            SessionSelect + " WHERE tenant_id=$1 AND purge_at>$2 ORDER BY created_at DESC LIMIT $3;", connection);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DeviceDiagnosticSession>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(ReadSession(reader));
        return result;
    }

    public async ValueTask<IReadOnlyList<DeviceDiagnosticTrace>> ListTracesAsync(
        Guid tenantId,
        Guid sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT t.id,t.session_id,t.tenant_id,t.device_id,t.sequence,t.operation_kind,t.correlation_id,
                   t.point_ids,t.request_frame::text,t.response_frame::text,t.decoded_payload,t.transformed_payload,
                   t.duration_ms,t.succeeded,t.error_code,t.error_message,t.captured_at
            FROM device_diagnostic_traces t
            INNER JOIN device_diagnostic_sessions s ON s.id=t.session_id
            WHERE t.tenant_id=$1 AND t.session_id=$2 AND s.purge_at>$3
            ORDER BY t.sequence;
            """, connection);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(sessionId);
        command.Parameters.AddWithValue(now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<DeviceDiagnosticTrace>();
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new DeviceDiagnosticTrace(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetInt64(4),
                (DeviceDiagnosticOperationKind)reader.GetInt16(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetFieldValue<string[]>(7), DeserializeFrame(reader, 8), DeserializeFrame(reader, 9),
                reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.GetDouble(12), reader.GetBoolean(13), reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetString(15), reader.GetFieldValue<DateTimeOffset>(16)));
        }
        return result;
    }

    public async ValueTask<DeviceDiagnosticSession> StopAsync(
        Guid tenantId,
        Guid sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE device_diagnostic_sessions
            SET status=CASE WHEN status=1 THEN 2 ELSE status END,
                ended_at=CASE WHEN status=1 THEN $3 ELSE ended_at END
            WHERE tenant_id=$1 AND id=$2 AND purge_at>$3
            RETURNING id,tenant_id,device_id,created_by,status,created_at,expires_at,purge_at,ended_at,max_entries,entry_count;
            """, connection);
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(sessionId);
        command.Parameters.AddWithValue(now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new ResourceNotFoundException("diagnostics.session_not_found", "诊断会话不存在或已超过保留期。");
        return ReadSession(reader);
    }

    public async ValueTask<DiagnosticAppendOutcome> AppendToActiveAsync(
        DeviceDiagnosticCapture capture,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        DeviceDiagnosticSession? session;
        await using (var select = new NpgsqlCommand(
            SessionSelect + " WHERE tenant_id=$1 AND device_id=$2 AND status=1 AND expires_at>$3 ORDER BY created_at DESC LIMIT 1 FOR UPDATE;",
            connection, transaction))
        {
            select.Parameters.AddWithValue(capture.TenantId);
            select.Parameters.AddWithValue(capture.DeviceId);
            select.Parameters.AddWithValue(now);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            session = await reader.ReadAsync(cancellationToken) ? ReadSession(reader) : null;
        }
        if (session is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return DiagnosticAppendOutcome.NoActiveSession;
        }

        var sequence = session.EntryCount + 1L;
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO device_diagnostic_traces
                (id,session_id,tenant_id,device_id,sequence,operation_kind,correlation_id,point_ids,
                 request_frame,response_frame,decoded_payload,transformed_payload,duration_ms,succeeded,error_code,error_message,captured_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17);
            """, connection, transaction))
        {
            insert.Parameters.AddWithValue(capture.Id);
            insert.Parameters.AddWithValue(session.Id);
            insert.Parameters.AddWithValue(capture.TenantId);
            insert.Parameters.AddWithValue(capture.DeviceId);
            insert.Parameters.AddWithValue(sequence);
            insert.Parameters.AddWithValue((short)capture.OperationKind);
            insert.Parameters.AddWithValue((object?)capture.CorrelationId ?? DBNull.Value);
            insert.Parameters.AddWithValue(capture.PointIds.ToArray());
            AddJsonParameter(insert, capture.RequestFrame);
            AddJsonParameter(insert, capture.ResponseFrame);
            insert.Parameters.AddWithValue((object?)capture.DecodedPayload ?? DBNull.Value);
            insert.Parameters.AddWithValue((object?)capture.TransformedPayload ?? DBNull.Value);
            insert.Parameters.AddWithValue(capture.DurationMilliseconds);
            insert.Parameters.AddWithValue(capture.Succeeded);
            insert.Parameters.AddWithValue((object?)capture.ErrorCode ?? DBNull.Value);
            insert.Parameters.AddWithValue((object?)capture.ErrorMessage ?? DBNull.Value);
            insert.Parameters.AddWithValue(capture.CapturedAt);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        var capacityReached = sequence >= session.MaxEntries;
        await using (var update = new NpgsqlCommand(
            """
            UPDATE device_diagnostic_sessions
            SET entry_count=$2,status=CASE WHEN $3 THEN 3 ELSE status END,
                ended_at=CASE WHEN $3 THEN $4 ELSE ended_at END
            WHERE id=$1;
            """, connection, transaction))
        {
            update.Parameters.AddWithValue(session.Id);
            update.Parameters.AddWithValue((int)sequence);
            update.Parameters.AddWithValue(capacityReached);
            update.Parameters.AddWithValue(now);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return capacityReached ? DiagnosticAppendOutcome.CapacityReached : DiagnosticAppendOutcome.Appended;
    }

    public async ValueTask<int> PurgeAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "DELETE FROM device_diagnostic_sessions WHERE purge_at<=$1;", connection);
        command.Parameters.AddWithValue(now);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<ActiveDiagnosticTarget>> ListActiveTargetsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT tenant_id,device_id
            FROM device_diagnostic_sessions
            WHERE status=1 AND expires_at>$1 AND entry_count<max_entries
            ORDER BY tenant_id,device_id;
            """, connection);
        command.Parameters.AddWithValue(now);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<ActiveDiagnosticTarget>();
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new ActiveDiagnosticTarget(reader.GetGuid(0), reader.GetGuid(1)));
        return result;
    }

    private const string SessionSelect =
        "SELECT id,tenant_id,device_id,created_by,status,created_at,expires_at,purge_at,ended_at,max_entries,entry_count FROM device_diagnostic_sessions";

    private static DeviceDiagnosticSession ReadSession(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3),
        (DeviceDiagnosticSessionStatus)reader.GetInt16(4), reader.GetFieldValue<DateTimeOffset>(5),
        reader.GetFieldValue<DateTimeOffset>(6), reader.GetFieldValue<DateTimeOffset>(7),
        reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8), reader.GetInt32(9), reader.GetInt32(10));

    private static DiagnosticFrame? DeserializeFrame(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : JsonSerializer.Deserialize<DiagnosticFrame>(reader.GetString(ordinal), JsonOptions);

    private static void AddSessionParameters(NpgsqlCommand command, DeviceDiagnosticSession session)
    {
        command.Parameters.AddWithValue(session.Id);
        command.Parameters.AddWithValue(session.TenantId);
        command.Parameters.AddWithValue(session.DeviceId);
        command.Parameters.AddWithValue(session.CreatedBy);
        command.Parameters.AddWithValue((short)session.Status);
        command.Parameters.AddWithValue(session.CreatedAt);
        command.Parameters.AddWithValue(session.ExpiresAt);
        command.Parameters.AddWithValue(session.PurgeAt);
        command.Parameters.AddWithValue((object?)session.EndedAt ?? DBNull.Value);
        command.Parameters.AddWithValue(session.MaxEntries);
        command.Parameters.AddWithValue(session.EntryCount);
    }

    private static void AddJsonParameter(NpgsqlCommand command, DiagnosticFrame? frame) =>
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = frame is null ? DBNull.Value : JsonSerializer.Serialize(frame, JsonOptions),
        });

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
