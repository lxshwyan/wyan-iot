using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Rules;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlRuleStore(PostgreSqlOptions options) : IRuleStore
{
    private const string Columns = "id, rule_key, tenant_id, name, version, status, alarm_type, severity, condition_json::text, cooldown_seconds, maximum_triggers_per_hour, linkage_json::text, created_at, published_at";

    public async ValueTask AddAsync(AutomationRule rule, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO automation_rules (id,rule_key,tenant_id,name,version,status,alarm_type,severity,condition_json,cooldown_seconds,maximum_triggers_per_hour,linkage_json,created_at,published_at) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, rule);
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("rule.version_duplicate", "Rule version already exists.");
        }
    }

    public async ValueTask UpdateAsync(AutomationRule rule, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        if (rule.Status == RuleStatus.Deprecated)
        {
            // Preserve the exact JSON of published versions, including legacy condition formats.
            await using var transition = new NpgsqlCommand("UPDATE automation_rules SET status=$1 WHERE id=$2 AND tenant_id=$3 AND status IN (2,3);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
            transition.Parameters.AddWithValue((short)rule.Status);
            transition.Parameters.AddWithValue(rule.Id);
            transition.Parameters.AddWithValue(rule.TenantId);
            if (await transition.ExecuteNonQueryAsync(cancellationToken) != 1) throw new DomainRuleException("rule.not_found", "Rule was not found.");
            return;
        }
        await using var command = new NpgsqlCommand(
            "UPDATE automation_rules SET name=$4,version=$5,status=$6,alarm_type=$7,severity=$8,condition_json=$9,cooldown_seconds=$10,maximum_triggers_per_hour=$11,linkage_json=$12,created_at=$13,published_at=$14 WHERE id=$1 AND tenant_id=$3;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, rule);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new DomainRuleException("rule.not_found", "Rule was not found.");
    }

    public async ValueTask<AutomationRule?> FindAsync(Guid tenantId, Guid ruleId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM automation_rules WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(ruleId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public ValueTask<IReadOnlyList<AutomationRule>> ListPublishedAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ListWhereAsync(tenantId, "status=2", cancellationToken);

    public ValueTask<IReadOnlyList<AutomationRule>> ListAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ListWhereAsync(tenantId, "true", cancellationToken);

    public async ValueTask<IReadOnlyList<AutomationRule>> ListVersionsAsync(Guid tenantId, Guid ruleKey, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM automation_rules WHERE tenant_id=$1 AND rule_key=$2 ORDER BY version;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(ruleKey);
        return await ReadManyAsync(command, cancellationToken);
    }

    private async ValueTask<IReadOnlyList<AutomationRule>> ListWhereAsync(Guid tenantId, string condition, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM automation_rules WHERE tenant_id=$1 AND {condition} ORDER BY rule_key, version;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        return await ReadManyAsync(command, cancellationToken);
    }

    private static async ValueTask<IReadOnlyList<AutomationRule>> ReadManyAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<AutomationRule>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static AutomationRule Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4),
        (RuleStatus)reader.GetInt16(5), reader.GetString(6), (AlarmSeverity)reader.GetInt16(7),
        JsonSerializer.Deserialize<RuleCondition>(reader.GetString(8))!, reader.GetInt32(9), reader.GetInt32(10),
        reader.IsDBNull(11) ? null : JsonSerializer.Deserialize<RuleLinkage>(reader.GetString(11)),
        reader.GetFieldValue<DateTimeOffset>(12), reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13));

    private static void AddParameters(NpgsqlCommand command, AutomationRule rule)
    {
        command.Parameters.AddWithValue(rule.Id);
        command.Parameters.AddWithValue(rule.RuleKey);
        command.Parameters.AddWithValue(rule.TenantId);
        command.Parameters.AddWithValue(rule.Name);
        command.Parameters.AddWithValue(rule.Version);
        command.Parameters.AddWithValue((short)rule.Status);
        command.Parameters.AddWithValue(rule.AlarmType);
        command.Parameters.AddWithValue((short)rule.Severity);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(rule.Condition) });
        command.Parameters.AddWithValue(rule.CooldownSeconds);
        command.Parameters.AddWithValue(rule.MaximumTriggersPerHour);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = rule.Linkage is null ? DBNull.Value : JsonSerializer.Serialize(rule.Linkage) });
        command.Parameters.AddWithValue(rule.CreatedAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)rule.PublishedAt ?? DBNull.Value });
    }
}

public sealed class PostgreSqlRuleEvaluationStateStore(PostgreSqlOptions options) : IRuleEvaluationStateStore
{
    public async ValueTask<RuleEvaluationState?> FindAsync(Guid ruleId, Guid deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT consecutive_matches,last_triggered_at,hour_window_start,hour_trigger_count,last_correlation_id,revision,match_started_at,last_sample_at FROM rule_evaluation_states WHERE rule_id=$1 AND device_id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(ruleId);
        command.Parameters.AddWithValue(deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new RuleEvaluationState(ruleId, deviceId, reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1),
            reader.GetFieldValue<DateTimeOffset>(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt64(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6), reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7));
    }

    public async ValueTask UpsertAsync(RuleEvaluationState state, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO rule_evaluation_states (rule_id,device_id,consecutive_matches,last_triggered_at,hour_window_start,hour_trigger_count,last_correlation_id,revision,match_started_at,last_sample_at)
            SELECT $1,$2,$3,$4,$5,$6,$7,$8,$10,$11
            WHERE $9=0 OR EXISTS (
                SELECT 1 FROM rule_evaluation_states
                WHERE rule_id=$1 AND device_id=$2 AND revision=$9
            )
            ON CONFLICT (rule_id,device_id) DO UPDATE SET consecutive_matches=$3,last_triggered_at=$4,hour_window_start=$5,hour_trigger_count=$6,last_correlation_id=$7,revision=$8,match_started_at=$10,last_sample_at=$11
            WHERE rule_evaluation_states.revision=$9;
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(state.RuleId);
        command.Parameters.AddWithValue(state.DeviceId);
        command.Parameters.AddWithValue(state.ConsecutiveMatches);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)state.LastTriggeredAt ?? DBNull.Value });
        command.Parameters.AddWithValue(state.HourWindowStart);
        command.Parameters.AddWithValue(state.HourTriggerCount);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)state.LastCorrelationId ?? DBNull.Value });
        command.Parameters.AddWithValue(state.Revision);
        command.Parameters.AddWithValue(expectedRevision);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)state.MatchStartedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)state.LastSampleAt ?? DBNull.Value });
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new DomainRuleException("rule.state_revision_conflict", "Rule evaluation state changed concurrently.");
    }
}

public sealed class PostgreSqlAlarmStore(PostgreSqlOptions options) : IAlarmStore
{
    private const string Columns = "id,tenant_id,rule_id,device_id,alarm_type,severity,status,message,correlation_id,occurrence_count,first_occurred_at,last_occurred_at,acknowledged_at,acknowledged_by,recovered_at,closed_at,scene_id";

    public async ValueTask<AlarmQueryPage> QueryAsync(Guid tenantId, IReadOnlySet<Guid>? deviceIds, bool activeOnly, int offset, int limit, CancellationToken cancellationToken = default, AlarmQueryFilter? filter = null)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        const string where = "WHERE tenant_id=$1 AND ($2::uuid[] IS NULL OR device_id=ANY($2)) AND (NOT $3 OR status IN (1,2)) AND ($4::smallint IS NULL OR status=$4) AND ($5::uuid[] IS NULL OR NOT (id=ANY($5))) AND ($6::text IS NULL OR position(lower($6) in lower(alarm_type || ' ' || message))>0)";
        await using var count = new NpgsqlCommand($"SELECT count(*) FROM alarms {where};", connection, transaction) { CommandTimeout = options.CommandTimeoutSeconds };
        void Filter(NpgsqlCommand command)
        {
            command.Parameters.AddWithValue(tenantId);
            command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid, Value = (object?)deviceIds?.ToArray() ?? DBNull.Value });
            command.Parameters.AddWithValue(activeOnly);
            command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = filter?.Status is { } status ? (short)status : DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid, Value = (object?)filter?.ExcludedIds?.ToArray() ?? DBNull.Value });
            command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Text, Value = string.IsNullOrWhiteSpace(filter?.Search) ? DBNull.Value : filter.Search.Trim() });
        }
        Filter(count);
        var total = checked((int)(long)(await count.ExecuteScalarAsync(cancellationToken) ?? 0L));
        await using var query = new NpgsqlCommand($"SELECT {Columns} FROM alarms {where} ORDER BY last_occurred_at DESC,id LIMIT $7 OFFSET $8;", connection, transaction) { CommandTimeout = options.CommandTimeoutSeconds };
        Filter(query);
        query.Parameters.AddWithValue(Math.Clamp(limit, 1, 500));
        query.Parameters.AddWithValue(Math.Max(0, offset));
        var result = new List<Alarm>();
        await using (var reader = await query.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken)) result.Add(Read(reader));
        await transaction.CommitAsync(cancellationToken);
        return new(result, total);
    }

    public async ValueTask<int> CountActiveAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM alarms WHERE tenant_id=$1 AND status IN (1,2);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        return checked((int)(long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L));
    }

    public ValueTask<Alarm?> FindAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default) => FindOneAsync($"SELECT {Columns} FROM alarms WHERE tenant_id=$1 AND id=$2;", tenantId, alarmId, cancellationToken);
    public ValueTask<Alarm?> FindOpenAsync(Guid tenantId, Guid ruleId, Guid deviceId, CancellationToken cancellationToken = default) => FindOpenInternalAsync(tenantId, ruleId, deviceId, cancellationToken);

    public async ValueTask UpsertAsync(Alarm alarm, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO alarms (id,tenant_id,rule_id,device_id,alarm_type,severity,status,message,correlation_id,occurrence_count,first_occurred_at,last_occurred_at,acknowledged_at,acknowledged_by,recovered_at,closed_at,scene_id)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17)
            ON CONFLICT (id) DO UPDATE SET status=$7,message=$8,correlation_id=$9,occurrence_count=$10,last_occurred_at=$12,acknowledged_at=$13,acknowledged_by=$14,recovered_at=$15,closed_at=$16;
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddParameters(command, alarm);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<Alarm>> ListAsync(Guid tenantId, AlarmStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        limit = Math.Clamp(limit, 1, 1000);
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM alarms WHERE tenant_id=$1 AND ($2::smallint IS NULL OR status=$2) ORDER BY last_occurred_at DESC LIMIT $3;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = status is null ? DBNull.Value : (short)status.Value });
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<Alarm>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(Read(reader));
        return values;
    }

    private async ValueTask<Alarm?> FindOneAsync(string sql, Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private async ValueTask<Alarm?> FindOpenInternalAsync(Guid tenantId, Guid ruleId, Guid deviceId, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM alarms WHERE tenant_id=$1 AND (rule_id=$2 OR scene_id=$2) AND device_id=$3 AND status IN (1,2) LIMIT 1;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(ruleId);
        command.Parameters.AddWithValue(deviceId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static Alarm Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? Guid.Empty : reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), (AlarmSeverity)reader.GetInt16(5), (AlarmStatus)reader.GetInt16(6), reader.GetString(7), reader.GetString(8), reader.GetInt32(9),
        reader.GetFieldValue<DateTimeOffset>(10), reader.GetFieldValue<DateTimeOffset>(11), reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12), reader.IsDBNull(13) ? null : reader.GetString(13), reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14), reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15), reader.IsDBNull(16) ? null : reader.GetGuid(16));

    private static void AddParameters(NpgsqlCommand command, Alarm alarm)
    {
        command.Parameters.AddWithValue(alarm.Id); command.Parameters.AddWithValue(alarm.TenantId); command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = alarm.SceneId is null ? alarm.RuleId : DBNull.Value }); command.Parameters.AddWithValue(alarm.DeviceId);
        command.Parameters.AddWithValue(alarm.AlarmType); command.Parameters.AddWithValue((short)alarm.Severity); command.Parameters.AddWithValue((short)alarm.Status); command.Parameters.AddWithValue(alarm.Message);
        command.Parameters.AddWithValue(alarm.CorrelationId); command.Parameters.AddWithValue(alarm.OccurrenceCount); command.Parameters.AddWithValue(alarm.FirstOccurredAt); command.Parameters.AddWithValue(alarm.LastOccurredAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)alarm.AcknowledgedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)alarm.AcknowledgedBy ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)alarm.RecoveredAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)alarm.ClosedAt ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)alarm.SceneId ?? DBNull.Value });
    }
}
