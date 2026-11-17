using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Fleet;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlFleetStore(PostgreSqlOptions options) : IFleetStore
{
    public async ValueTask AddGroupAsync(DeviceGroup group, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO device_groups (id,tenant_id,parent_group_id,name,description,created_at,updated_at,revision) VALUES ($1,$2,$3,$4,$5,$6,$7,$8);",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddGroupParameters(command, group);
        try { await command.ExecuteNonQueryAsync(cancellationToken); }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new DomainRuleException("fleet.group_name_duplicate", "设备分组名称已存在。");
        }
    }

    public async ValueTask<DeviceGroup?> FindGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default)
    {
        var groups = await ReadGroupsAsync(tenantId, groupId, cancellationToken);
        return groups.SingleOrDefault();
    }

    public ValueTask<IReadOnlyList<DeviceGroup>> ListGroupsAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
        ReadGroupsAsync(tenantId, null, cancellationToken);

    public async ValueTask UpdateGroupAsync(DeviceGroup group, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using (var update = new NpgsqlCommand(
                "UPDATE device_groups SET parent_group_id=$3,name=$4,description=$5,updated_at=$6,revision=$7 WHERE tenant_id=$1 AND id=$2 AND revision=$8;",
                connection, transaction)
            { CommandTimeout = options.CommandTimeoutSeconds })
            {
                update.Parameters.AddWithValue(group.TenantId);
                update.Parameters.AddWithValue(group.Id);
                update.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)group.ParentGroupId ?? DBNull.Value });
                update.Parameters.AddWithValue(group.Name);
                update.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)group.Description ?? DBNull.Value });
                update.Parameters.AddWithValue(group.UpdatedAt);
                update.Parameters.AddWithValue(group.Revision);
                update.Parameters.AddWithValue(expectedRevision);
                if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                    throw new DomainRuleException("fleet.group_revision_conflict", "设备分组已被其他操作修改，请刷新后重试。");
            }

            await using (var deleteMembers = new NpgsqlCommand(
                "DELETE FROM device_group_members WHERE tenant_id=$1 AND group_id=$2;",
                connection, transaction)
            { CommandTimeout = options.CommandTimeoutSeconds })
            {
                deleteMembers.Parameters.AddWithValue(group.TenantId);
                deleteMembers.Parameters.AddWithValue(group.Id);
                await deleteMembers.ExecuteNonQueryAsync(cancellationToken);
            }

            if (group.DeviceIds.Count > 0)
            {
                await using var addMembers = new NpgsqlCommand(
                    "INSERT INTO device_group_members (group_id,tenant_id,device_id) SELECT $1,$2,unnest($3::uuid[]);",
                    connection, transaction)
                { CommandTimeout = options.CommandTimeoutSeconds };
                addMembers.Parameters.AddWithValue(group.Id);
                addMembers.Parameters.AddWithValue(group.TenantId);
                addMembers.Parameters.AddWithValue(group.DeviceIds.ToArray());
                await addMembers.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DomainRuleException("fleet.group_name_duplicate", "设备分组名称已存在。");
        }
    }

    public async ValueTask<bool> DeleteGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM device_groups WHERE tenant_id=$1 AND id=$2;", connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(groupId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<IReadOnlyList<DeviceTag>> ListTagsAsync(Guid tenantId, Guid? deviceId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT tenant_id,device_id,tag_key,tag_value,updated_at FROM device_tags WHERE tenant_id=$1 AND ($2::uuid IS NULL OR device_id=$2) ORDER BY device_id,tag_key;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)deviceId ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var values = new List<DeviceTag>();
        while (await reader.ReadAsync(cancellationToken))
            values.Add(new DeviceTag(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(4)));
        return values;
    }

    public async ValueTask UpsertTagAsync(DeviceTag tag, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "INSERT INTO device_tags (tenant_id,device_id,tag_key,tag_value,updated_at) VALUES ($1,$2,$3,$4,$5) ON CONFLICT (tenant_id,device_id,tag_key) DO UPDATE SET tag_value=$4,updated_at=$5;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tag.TenantId);
        command.Parameters.AddWithValue(tag.DeviceId);
        command.Parameters.AddWithValue(tag.Key);
        command.Parameters.AddWithValue(tag.Value);
        command.Parameters.AddWithValue(tag.UpdatedAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<bool> RemoveTagAsync(Guid tenantId, Guid deviceId, string key, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM device_tags WHERE tenant_id=$1 AND device_id=$2 AND tag_key=$3;", connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(deviceId);
        command.Parameters.AddWithValue(key);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async ValueTask<IReadOnlyList<DeviceGroup>> ReadGroupsAsync(
        Guid tenantId,
        Guid? groupId,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT g.id,g.tenant_id,g.parent_group_id,g.name,g.description,g.created_at,g.updated_at,g.revision,
                   COALESCE(array_agg(m.device_id) FILTER (WHERE m.device_id IS NOT NULL), ARRAY[]::uuid[])
            FROM device_groups g
            LEFT JOIN device_group_members m ON m.group_id=g.id AND m.tenant_id=g.tenant_id
            WHERE g.tenant_id=$1 AND ($2::uuid IS NULL OR g.id=$2)
            GROUP BY g.id,g.tenant_id,g.parent_group_id,g.name,g.description,g.created_at,g.updated_at,g.revision
            ORDER BY g.parent_group_id NULLS FIRST,g.name;
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)groupId ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var groups = new List<DeviceGroup>();
        while (await reader.ReadAsync(cancellationToken))
        {
            groups.Add(new DeviceGroup(
                reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetFieldValue<Guid[]>(8).ToHashSet(), reader.GetFieldValue<DateTimeOffset>(5),
                reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt64(7)));
        }
        return groups;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static void AddGroupParameters(NpgsqlCommand command, DeviceGroup group)
    {
        command.Parameters.AddWithValue(group.Id);
        command.Parameters.AddWithValue(group.TenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)group.ParentGroupId ?? DBNull.Value });
        command.Parameters.AddWithValue(group.Name);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)group.Description ?? DBNull.Value });
        command.Parameters.AddWithValue(group.CreatedAt);
        command.Parameters.AddWithValue(group.UpdatedAt);
        command.Parameters.AddWithValue(group.Revision);
    }
}
