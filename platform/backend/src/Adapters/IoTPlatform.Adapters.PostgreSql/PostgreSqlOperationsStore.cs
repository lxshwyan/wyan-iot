using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Operations;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlOperationsStore(PostgreSqlOptions options) : IOperationsStore
{
    private const string GroupColumns = "id,tenant_id,name,member_subject_ids::text,enabled,created_at,updated_at,revision";
    private const string PolicyColumns = "id,tenant_id,name,minimum_severity,stages::text,auto_create_work_order,enabled,created_at,updated_at,revision";
    private const string IncidentColumns = "id,tenant_id,alarm_id,device_id,policy_id,severity,alarm_type,summary,correlation_id,status,current_stage,first_occurred_at,last_occurred_at,next_escalation_at,acknowledged_at,acknowledged_by,recovered_at,closed_at,work_order_id,revision";
    private const string NotificationColumns = "id,tenant_id,incident_id,alarm_id,responder_group_id,recipient_subject_id,stage,title,body,deduplication_key,created_at,delivered_at,read_at";
    private const string WorkOrderColumns = "id,tenant_id,alarm_id,incident_id,number,title,description,priority,status,assigned_to,created_by,created_at,updated_at,accepted_at,started_at,verification_requested_at,closed_at,resolution,revision";
    private const string ActivityColumns = "id,tenant_id,work_order_id,action,actor,comment,status,created_at";

    public async ValueTask<IReadOnlyDictionary<Guid, AlarmProcessingLink>> GetAlarmLinksAsync(Guid tenantId, IReadOnlySet<Guid> alarmIds, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT a.id, i.id, i.status, i.current_stage, i.next_escalation_at, w.id, w.number
            FROM unnest($2::uuid[]) a(id)
            LEFT JOIN operations_alarm_incidents i ON i.tenant_id=$1 AND i.alarm_id=a.id
            LEFT JOIN operations_work_orders w ON w.tenant_id=$1 AND w.alarm_id=a.id
            """, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(alarmIds.ToArray());
        await using var reader = await command.ExecuteReaderAsync(ct);
        var links = new Dictionary<Guid, AlarmProcessingLink>();
        while (await reader.ReadAsync(ct))
            links.Add(reader.GetGuid(0), new(reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.IsDBNull(2) ? null : (IncidentStatus)reader.GetInt16(2), reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
        return links;
    }

    public async ValueTask AddResponderGroupAsync(ResponderGroup group, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO operations_responder_groups (id,tenant_id,name,member_subject_ids,enabled,created_at,updated_at,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddGroup(command, group);
        await ExecuteUniqueAsync(command, "operations.group_name_duplicate", "同一租户内的响应组名称不能重复。", cancellationToken);
    }

    public ValueTask<ResponderGroup?> FindResponderGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default) =>
        FindGroupAsync(tenantId, groupId, cancellationToken);

    public async ValueTask<IReadOnlyList<ResponderGroup>> ListResponderGroupsAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {GroupColumns} FROM operations_responder_groups WHERE tenant_id=$1 ORDER BY name;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<ResponderGroup>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadGroup(reader));
        return values;
    }

    public async ValueTask UpdateResponderGroupAsync(ResponderGroup group, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE operations_responder_groups SET name=$3,member_subject_ids=$4,enabled=$5,updated_at=$7,revision=$8 WHERE tenant_id=$2 AND id=$1 AND revision=$9;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddGroup(command, group);
        command.Parameters.AddWithValue(expectedRevision);
        await EnsureUpdatedAsync(command, "operations.group_revision_conflict", "响应组已被其他操作修改，请刷新后重试。", cancellationToken);
    }

    public async ValueTask AddPolicyAsync(AlarmEscalationPolicy policy, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO operations_escalation_policies (id,tenant_id,name,minimum_severity,stages,auto_create_work_order,enabled,created_at,updated_at,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddPolicy(command, policy);
        await ExecuteUniqueAsync(command, "operations.policy_name_duplicate", "同一租户内的升级策略名称不能重复。", cancellationToken);
    }

    public ValueTask<AlarmEscalationPolicy?> FindPolicyAsync(Guid tenantId, Guid policyId, CancellationToken cancellationToken = default) =>
        FindPolicyInternalAsync(tenantId, policyId, cancellationToken);

    public ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListPoliciesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ListPoliciesInternalAsync(tenantId, false, cancellationToken);

    public ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListEnabledPoliciesAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ListPoliciesInternalAsync(tenantId, true, cancellationToken);

    public async ValueTask UpdatePolicyAsync(AlarmEscalationPolicy policy, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "UPDATE operations_escalation_policies SET name=$3,minimum_severity=$4,stages=$5,auto_create_work_order=$6,enabled=$7,updated_at=$9,revision=$10 WHERE tenant_id=$2 AND id=$1 AND revision=$11;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddPolicy(command, policy);
        command.Parameters.AddWithValue(expectedRevision);
        await EnsureUpdatedAsync(command, "operations.policy_revision_conflict", "升级策略已被其他操作修改，请刷新后重试。", cancellationToken);
    }

    public async ValueTask<bool> TryAddIncidentAsync(AlarmIncident incident, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO operations_alarm_incidents
              (id,tenant_id,alarm_id,device_id,policy_id,severity,alarm_type,summary,correlation_id,status,current_stage,first_occurred_at,last_occurred_at,next_escalation_at,acknowledged_at,acknowledged_by,recovered_at,closed_at,work_order_id,revision)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20)
            ON CONFLICT (tenant_id,alarm_id) DO NOTHING;
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddIncident(command, incident);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<AlarmIncident?> FindIncidentByAlarmAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {IncidentColumns} FROM operations_alarm_incidents WHERE tenant_id=$1 AND alarm_id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(alarmId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadIncident(reader) : null;
    }

    public ValueTask<IReadOnlyList<AlarmIncident>> ListIncidentsAsync(Guid tenantId, int limit, CancellationToken cancellationToken = default) =>
        ListIncidentsInternalAsync(tenantId, null, limit, cancellationToken);

    public ValueTask<IReadOnlyList<AlarmIncident>> ListDueIncidentsAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken = default) =>
        ListIncidentsInternalAsync(null, now, limit, cancellationToken);

    public async ValueTask UpdateIncidentAsync(AlarmIncident incident, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE operations_alarm_incidents SET
              severity=$6,alarm_type=$7,summary=$8,correlation_id=$9,status=$10,current_stage=$11,
              first_occurred_at=$12,last_occurred_at=$13,next_escalation_at=$14,acknowledged_at=$15,
              acknowledged_by=$16,recovered_at=$17,closed_at=$18,work_order_id=$19,revision=$20
            WHERE tenant_id=$2 AND id=$1 AND revision=$21;
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddIncident(command, incident);
        command.Parameters.AddWithValue(expectedRevision);
        await EnsureUpdatedAsync(command, "operations.incident_revision_conflict", "告警事件已被其他操作修改。", cancellationToken);
    }

    public async ValueTask<bool> TryAddNotificationAsync(OperationsNotification notification, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO operations_notifications
              (id,tenant_id,incident_id,alarm_id,responder_group_id,recipient_subject_id,stage,title,body,deduplication_key,created_at,delivered_at,read_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13)
            ON CONFLICT (deduplication_key) DO NOTHING;
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddNotification(command, notification);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<OperationsNotification?> FindNotificationAsync(Guid tenantId, Guid notificationId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {NotificationColumns} FROM operations_notifications WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(notificationId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadNotification(reader) : null;
    }

    public async ValueTask<IReadOnlyList<OperationsNotification>> ListNotificationsAsync(Guid tenantId, string recipientSubjectId, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {NotificationColumns} FROM operations_notifications WHERE tenant_id=$1 AND recipient_subject_id=$2 ORDER BY created_at DESC LIMIT $3;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(recipientSubjectId);
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<OperationsNotification>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadNotification(reader));
        return values;
    }

    public async ValueTask UpdateNotificationAsync(OperationsNotification notification, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("UPDATE operations_notifications SET read_at=$3 WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(notification.TenantId);
        command.Parameters.AddWithValue(notification.Id);
        command.Parameters.Add(NullableTimestamp(notification.ReadAt));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new ResourceNotFoundException("operations.notification_not_found", "通知不存在。");
    }

    public async ValueTask AddWorkOrderAsync(WorkOrder workOrder, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO operations_work_orders
              (id,tenant_id,alarm_id,incident_id,number,title,description,priority,status,assigned_to,created_by,created_at,updated_at,accepted_at,started_at,verification_requested_at,closed_at,resolution,revision)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19);
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddWorkOrder(command, workOrder);
        await ExecuteUniqueAsync(command, "operations.work_order_alarm_duplicate", "该告警已经关联工单。", cancellationToken);
    }

    public ValueTask<WorkOrder?> FindWorkOrderAsync(Guid tenantId, Guid workOrderId, CancellationToken cancellationToken = default) =>
        FindWorkOrderInternalAsync(tenantId, workOrderId, false, cancellationToken);

    public ValueTask<WorkOrder?> FindWorkOrderByAlarmAsync(Guid tenantId, Guid alarmId, CancellationToken cancellationToken = default) =>
        FindWorkOrderInternalAsync(tenantId, alarmId, true, cancellationToken);

    public async ValueTask<IReadOnlyList<WorkOrder>> ListWorkOrdersAsync(Guid tenantId, WorkOrderStatus? status, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {WorkOrderColumns} FROM operations_work_orders WHERE tenant_id=$1 AND ($2::smallint IS NULL OR status=$2) ORDER BY updated_at DESC LIMIT $3;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Smallint, Value = status is null ? DBNull.Value : (short)status.Value });
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<WorkOrder>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadWorkOrder(reader));
        return values;
    }

    public async ValueTask UpdateWorkOrderAsync(WorkOrder workOrder, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE operations_work_orders SET
              title=$6,description=$7,priority=$8,status=$9,assigned_to=$10,updated_at=$13,
              accepted_at=$14,started_at=$15,verification_requested_at=$16,closed_at=$17,resolution=$18,revision=$19
            WHERE tenant_id=$2 AND id=$1 AND revision=$20;
            """, connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddWorkOrder(command, workOrder);
        command.Parameters.AddWithValue(expectedRevision);
        await EnsureUpdatedAsync(command, "operations.work_order_revision_conflict", "工单已被其他操作修改，请刷新后重试。", cancellationToken);
    }

    public async ValueTask AddWorkOrderActivityAsync(WorkOrderActivity activity, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("INSERT INTO operations_work_order_activities (id,tenant_id,work_order_id,action,actor,comment,status,created_at) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(activity.Id);
        command.Parameters.AddWithValue(activity.TenantId);
        command.Parameters.AddWithValue(activity.WorkOrderId);
        command.Parameters.AddWithValue(activity.Action);
        command.Parameters.AddWithValue(activity.Actor);
        command.Parameters.Add(NullableVarchar(activity.Comment));
        command.Parameters.AddWithValue((short)activity.Status);
        command.Parameters.AddWithValue(activity.CreatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<WorkOrderActivity>> ListWorkOrderActivitiesAsync(Guid tenantId, Guid workOrderId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {ActivityColumns} FROM operations_work_order_activities WHERE tenant_id=$1 AND work_order_id=$2 ORDER BY created_at;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(workOrderId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<WorkOrderActivity>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadActivity(reader));
        return values;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private async ValueTask<ResponderGroup?> FindGroupAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {GroupColumns} FROM operations_responder_groups WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadGroup(reader) : null;
    }

    private async ValueTask<AlarmEscalationPolicy?> FindPolicyInternalAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {PolicyColumns} FROM operations_escalation_policies WHERE tenant_id=$1 AND id=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPolicy(reader) : null;
    }

    private async ValueTask<IReadOnlyList<AlarmEscalationPolicy>> ListPoliciesInternalAsync(Guid tenantId, bool enabledOnly, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {PolicyColumns} FROM operations_escalation_policies WHERE tenant_id=$1 AND (NOT $2 OR enabled) ORDER BY created_at;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(enabledOnly);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<AlarmEscalationPolicy>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadPolicy(reader));
        return values;
    }

    private async ValueTask<IReadOnlyList<AlarmIncident>> ListIncidentsInternalAsync(Guid? tenantId, DateTimeOffset? dueAt, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var sql = tenantId is not null
            ? $"SELECT {IncidentColumns} FROM operations_alarm_incidents WHERE tenant_id=$1 ORDER BY last_occurred_at DESC LIMIT $2;"
            : $"SELECT {IncidentColumns} FROM operations_alarm_incidents WHERE status=1 AND next_escalation_at IS NOT NULL AND next_escalation_at <= $1 ORDER BY next_escalation_at LIMIT $2;";
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        if (tenantId is not null) command.Parameters.AddWithValue(tenantId.Value);
        else command.Parameters.AddWithValue(dueAt!.Value);
        command.Parameters.AddWithValue(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<AlarmIncident>();
        while (await reader.ReadAsync(cancellationToken)) values.Add(ReadIncident(reader));
        return values;
    }

    private async ValueTask<WorkOrder?> FindWorkOrderInternalAsync(Guid tenantId, Guid id, bool byAlarm, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {WorkOrderColumns} FROM operations_work_orders WHERE tenant_id=$1 AND {(byAlarm ? "alarm_id" : "id")}=$2;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWorkOrder(reader) : null;
    }

    private static ResponderGroup ReadGroup(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2),
        JsonSerializer.Deserialize<string[]>(reader.GetString(3)) ?? [], reader.GetBoolean(4),
        reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt64(7));

    private static AlarmEscalationPolicy ReadPolicy(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), (OperationsSeverity)reader.GetInt16(3),
        JsonSerializer.Deserialize<EscalationStage[]>(reader.GetString(4)) ?? [], reader.GetBoolean(5), reader.GetBoolean(6),
        reader.GetFieldValue<DateTimeOffset>(7), reader.GetFieldValue<DateTimeOffset>(8), reader.GetInt64(9));

    private static AlarmIncident ReadIncident(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4),
        (OperationsSeverity)reader.GetInt16(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
        (IncidentStatus)reader.GetInt16(9), reader.GetInt32(10), reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13), reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
        reader.IsDBNull(15) ? null : reader.GetString(15), reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
        reader.IsDBNull(17) ? null : reader.GetFieldValue<DateTimeOffset>(17), reader.IsDBNull(18) ? null : reader.GetGuid(18), reader.GetInt64(19));

    private static OperationsNotification ReadNotification(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(4), reader.GetString(5), reader.GetInt32(6),
        reader.GetString(7), reader.GetString(8), reader.GetString(9), reader.GetFieldValue<DateTimeOffset>(10), reader.GetFieldValue<DateTimeOffset>(11),
        reader.IsDBNull(12) ? null : reader.GetFieldValue<DateTimeOffset>(12));

    private static WorkOrder ReadWorkOrder(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6), (WorkOrderPriority)reader.GetInt16(7), (WorkOrderStatus)reader.GetInt16(8),
        reader.IsDBNull(9) ? null : reader.GetString(9), reader.GetString(10), reader.GetFieldValue<DateTimeOffset>(11), reader.GetFieldValue<DateTimeOffset>(12),
        reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13), reader.IsDBNull(14) ? null : reader.GetFieldValue<DateTimeOffset>(14),
        reader.IsDBNull(15) ? null : reader.GetFieldValue<DateTimeOffset>(15), reader.IsDBNull(16) ? null : reader.GetFieldValue<DateTimeOffset>(16),
        reader.IsDBNull(17) ? null : reader.GetString(17), reader.GetInt64(18));

    private static WorkOrderActivity ReadActivity(NpgsqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5), (WorkOrderStatus)reader.GetInt16(6), reader.GetFieldValue<DateTimeOffset>(7));

    private static void AddGroup(NpgsqlCommand command, ResponderGroup group)
    {
        command.Parameters.AddWithValue(group.Id); command.Parameters.AddWithValue(group.TenantId); command.Parameters.AddWithValue(group.Name);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(group.MemberSubjectIds) });
        command.Parameters.AddWithValue(group.Enabled); command.Parameters.AddWithValue(group.CreatedAt); command.Parameters.AddWithValue(group.UpdatedAt); command.Parameters.AddWithValue(group.Revision);
    }

    private static void AddPolicy(NpgsqlCommand command, AlarmEscalationPolicy policy)
    {
        command.Parameters.AddWithValue(policy.Id); command.Parameters.AddWithValue(policy.TenantId); command.Parameters.AddWithValue(policy.Name); command.Parameters.AddWithValue((short)policy.MinimumSeverity);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(policy.Stages) });
        command.Parameters.AddWithValue(policy.AutoCreateWorkOrder); command.Parameters.AddWithValue(policy.Enabled); command.Parameters.AddWithValue(policy.CreatedAt); command.Parameters.AddWithValue(policy.UpdatedAt); command.Parameters.AddWithValue(policy.Revision);
    }

    private static void AddIncident(NpgsqlCommand command, AlarmIncident incident)
    {
        command.Parameters.AddWithValue(incident.Id); command.Parameters.AddWithValue(incident.TenantId); command.Parameters.AddWithValue(incident.AlarmId); command.Parameters.AddWithValue(incident.DeviceId); command.Parameters.AddWithValue(incident.PolicyId);
        command.Parameters.AddWithValue((short)incident.Severity); command.Parameters.AddWithValue(incident.AlarmType); command.Parameters.AddWithValue(incident.Summary); command.Parameters.AddWithValue(incident.CorrelationId); command.Parameters.AddWithValue((short)incident.Status);
        command.Parameters.AddWithValue(incident.CurrentStage); command.Parameters.AddWithValue(incident.FirstOccurredAt); command.Parameters.AddWithValue(incident.LastOccurredAt); command.Parameters.Add(NullableTimestamp(incident.NextEscalationAt));
        command.Parameters.Add(NullableTimestamp(incident.AcknowledgedAt)); command.Parameters.Add(NullableVarchar(incident.AcknowledgedBy)); command.Parameters.Add(NullableTimestamp(incident.RecoveredAt)); command.Parameters.Add(NullableTimestamp(incident.ClosedAt));
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)incident.WorkOrderId ?? DBNull.Value }); command.Parameters.AddWithValue(incident.Revision);
    }

    private static void AddNotification(NpgsqlCommand command, OperationsNotification value)
    {
        command.Parameters.AddWithValue(value.Id); command.Parameters.AddWithValue(value.TenantId); command.Parameters.AddWithValue(value.IncidentId); command.Parameters.AddWithValue(value.AlarmId); command.Parameters.AddWithValue(value.ResponderGroupId);
        command.Parameters.AddWithValue(value.RecipientSubjectId); command.Parameters.AddWithValue(value.Stage); command.Parameters.AddWithValue(value.Title); command.Parameters.AddWithValue(value.Body); command.Parameters.AddWithValue(value.DeduplicationKey);
        command.Parameters.AddWithValue(value.CreatedAt); command.Parameters.AddWithValue(value.DeliveredAt); command.Parameters.Add(NullableTimestamp(value.ReadAt));
    }

    private static void AddWorkOrder(NpgsqlCommand command, WorkOrder value)
    {
        command.Parameters.AddWithValue(value.Id); command.Parameters.AddWithValue(value.TenantId); command.Parameters.AddWithValue(value.AlarmId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)value.IncidentId ?? DBNull.Value });
        command.Parameters.AddWithValue(value.Number); command.Parameters.AddWithValue(value.Title); command.Parameters.AddWithValue(value.Description); command.Parameters.AddWithValue((short)value.Priority); command.Parameters.AddWithValue((short)value.Status);
        command.Parameters.Add(NullableVarchar(value.AssignedTo)); command.Parameters.AddWithValue(value.CreatedBy); command.Parameters.AddWithValue(value.CreatedAt); command.Parameters.AddWithValue(value.UpdatedAt);
        command.Parameters.Add(NullableTimestamp(value.AcceptedAt)); command.Parameters.Add(NullableTimestamp(value.StartedAt)); command.Parameters.Add(NullableTimestamp(value.VerificationRequestedAt)); command.Parameters.Add(NullableTimestamp(value.ClosedAt));
        command.Parameters.Add(NullableVarchar(value.Resolution)); command.Parameters.AddWithValue(value.Revision);
    }

    private static NpgsqlParameter NullableTimestamp(DateTimeOffset? value) => new() { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)value ?? DBNull.Value };
    private static NpgsqlParameter NullableVarchar(string? value) => new() { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)value ?? DBNull.Value };

    private static async ValueTask EnsureUpdatedAsync(NpgsqlCommand command, string code, string message, CancellationToken cancellationToken)
    {
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) throw new DomainRuleException(code, message);
    }

    private static async ValueTask ExecuteUniqueAsync(NpgsqlCommand command, string code, string message, CancellationToken cancellationToken)
    {
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException(code, message);
        }
    }
}
