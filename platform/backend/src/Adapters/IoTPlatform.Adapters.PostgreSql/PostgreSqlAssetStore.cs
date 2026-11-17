using System.Data;
using System.Text.Json;
using IoTPlatform.BuildingBlocks.Domain;
using IoTPlatform.Modules.Assets;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlAssetStore(PostgreSqlOptions options) : IAssetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async ValueTask<AssetCatalogueSnapshot> LoadAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
        var revision = await GetCatalogueRevisionAsync(connection, transaction, tenantId, false, cancellationToken);
        var nodes = await ReadNodesAsync(connection, transaction, tenantId, cancellationToken);
        var placements = await ReadPlacementsAsync(connection, transaction, tenantId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new AssetCatalogueSnapshot(tenantId, revision, nodes, placements);
    }

    public async ValueTask<bool> TryAddNodeAsync(
        AssetNode node,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            if (!await LockExpectedRevisionAsync(connection, transaction, node.TenantId, expectedCatalogueRevision, cancellationToken))
                return false;
            var nodes = await ReadNodesAsync(connection, transaction, node.TenantId, cancellationToken);
            AssetRules.EnsureTopology(nodes.Append(node).ToArray());
            await InsertNodeAsync(connection, transaction, node, cancellationToken);
            await AdvanceCatalogueAsync(connection, transaction, node.TenantId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DomainRuleException("assets.code_duplicate", "同一租户内的资产编码不能重复。");
        }
    }

    public async ValueTask<bool> TryUpdateNodeAsync(
        AssetNode node,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            if (!await LockExpectedRevisionAsync(connection, transaction, node.TenantId, expectedCatalogueRevision, cancellationToken))
                return false;
            var nodes = await ReadNodesAsync(connection, transaction, node.TenantId, cancellationToken);
            var placements = await ReadPlacementsAsync(connection, transaction, node.TenantId, cancellationToken);
            if (!nodes.Any(item => item.Id == node.Id && item.Revision == expectedNodeRevision)) return false;
            var prospective = nodes.Select(item => item.Id == node.Id ? node : item).ToArray();
            AssetRules.EnsureTopology(prospective);
            AssetRules.EnsurePlacements(prospective, placements);

            await using var command = new NpgsqlCommand(
                """
                UPDATE asset_nodes
                SET parent_id=$3,code=$4,name=$5,description=$6,rack_units=$7,updated_at=$8,revision=$9
                WHERE tenant_id=$1 AND id=$2 AND revision=$10;
                """,
                connection, transaction)
            { CommandTimeout = options.CommandTimeoutSeconds };
            AddNodeUpdateParameters(command, node, expectedNodeRevision);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return false;
            await AdvanceCatalogueAsync(connection, transaction, node.TenantId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DomainRuleException("assets.code_duplicate", "同一租户内的资产编码不能重复。");
        }
    }

    public async ValueTask<bool> TryDeleteNodeAsync(
        Guid tenantId,
        Guid nodeId,
        long expectedNodeRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockExpectedRevisionAsync(connection, transaction, tenantId, expectedCatalogueRevision, cancellationToken))
            return false;

        await using var command = new NpgsqlCommand(
            "DELETE FROM asset_nodes WHERE tenant_id=$1 AND id=$2 AND revision=$3;",
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(nodeId);
        command.Parameters.AddWithValue(expectedNodeRevision);
        try
        {
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return false;
            await AdvanceCatalogueAsync(connection, transaction, tenantId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DomainRuleException("assets.node_in_use", "请先移除子节点和设备绑定，再删除当前资产。");
        }
    }

    public async ValueTask<bool> TryUpsertPlacementAsync(
        AssetPlacement placement,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockExpectedRevisionAsync(connection, transaction, placement.TenantId, expectedCatalogueRevision, cancellationToken))
            return false;

        var nodes = await ReadNodesAsync(connection, transaction, placement.TenantId, cancellationToken);
        var placements = await ReadPlacementsAsync(connection, transaction, placement.TenantId, cancellationToken);
        var current = placements.SingleOrDefault(item => item.DeviceId == placement.DeviceId);
        if ((current is null && placement.Revision != 1)
            || (current is not null && placement.Revision != current.Revision + 1))
        {
            return false;
        }

        var prospective = placements.Where(item => item.DeviceId != placement.DeviceId).Append(placement).ToArray();
        AssetRules.EnsurePlacements(nodes, prospective);
        await UpsertPlacementAsync(connection, transaction, placement, cancellationToken);
        await AdvanceCatalogueAsync(connection, transaction, placement.TenantId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask<bool> TryRemovePlacementAsync(
        Guid tenantId,
        Guid deviceId,
        long expectedPlacementRevision,
        long expectedCatalogueRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockExpectedRevisionAsync(connection, transaction, tenantId, expectedCatalogueRevision, cancellationToken))
            return false;

        await using var command = new NpgsqlCommand(
            "DELETE FROM asset_placements WHERE tenant_id=$1 AND device_id=$2 AND revision=$3;",
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(deviceId);
        command.Parameters.AddWithValue(expectedPlacementRevision);
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1) return false;
        await AdvanceCatalogueAsync(connection, transaction, tenantId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async ValueTask AddImportPlanAsync(
        AssetImportPlan plan,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO asset_import_plans
                (id,tenant_id,status,expected_catalogue_revision,payload,created_at,expires_at,completed_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8);
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddPlanParameters(command, plan);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<AssetImportPlan?> FindImportPlanAsync(
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM asset_import_plans WHERE tenant_id=$1 AND id=$2;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(planId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string json ? DeserializePlan(json) : null;
    }

    public async ValueTask<IReadOnlyList<AssetImportPlan>> ListImportPlansAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM asset_import_plans WHERE tenant_id=$1 ORDER BY created_at DESC;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        var plans = new List<AssetImportPlan>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) plans.Add(DeserializePlan(reader.GetString(0)));
        return plans;
    }

    public async ValueTask<AssetImportPlan> CommitImportPlanAsync(
        Guid tenantId,
        Guid planId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var plan = await LockImportPlanAsync(connection, transaction, tenantId, planId, cancellationToken)
            ?? throw new DomainRuleException("assets.import_plan_not_found", "资产导入计划不存在。");
        if (plan.Status == AssetImportPlanStatus.Completed)
        {
            await transaction.CommitAsync(cancellationToken);
            return plan;
        }
        if (plan.ExpiresAt <= now)
            throw new DomainRuleException("assets.import_plan_expired", "资产导入计划已过期，请重新预检。");
        if (!await LockExpectedRevisionAsync(connection, transaction, tenantId, plan.ExpectedCatalogueRevision, cancellationToken))
            throw new DomainRuleException("assets.catalogue_revision_conflict", "资产目录已变化，请重新预检。");

        var createdNodes = plan.Nodes.Where(item => item.Action == AssetImportAction.Create).Select(item => item.Node).ToArray();
        var createdPlacements = plan.Placements.Where(item => item.Action == AssetImportAction.Create).Select(item => item.Placement).ToArray();
        var nodes = await ReadNodesAsync(connection, transaction, tenantId, cancellationToken);
        var placements = await ReadPlacementsAsync(connection, transaction, tenantId, cancellationToken);
        var replacedDeviceIds = createdPlacements.Select(item => item.DeviceId).ToHashSet();
        var prospectiveNodes = nodes.Concat(createdNodes).ToArray();
        var prospectivePlacements = placements.Where(item => !replacedDeviceIds.Contains(item.DeviceId))
            .Concat(createdPlacements).ToArray();
        AssetRules.EnsureTopology(prospectiveNodes);
        AssetRules.EnsurePlacements(prospectiveNodes, prospectivePlacements);

        try
        {
            foreach (var node in createdNodes)
                await InsertNodeAsync(connection, transaction, node, cancellationToken);
            foreach (var placement in createdPlacements)
                await UpsertPlacementAsync(connection, transaction, placement, cancellationToken);
            if (createdNodes.Length > 0 || createdPlacements.Length > 0)
                await AdvanceCatalogueAsync(connection, transaction, tenantId, cancellationToken);

            var completed = plan.Complete(now);
            await using var update = new NpgsqlCommand(
                "UPDATE asset_import_plans SET status=$3,payload=$4,completed_at=$5 WHERE tenant_id=$1 AND id=$2;",
                connection, transaction)
            { CommandTimeout = options.CommandTimeoutSeconds };
            update.Parameters.AddWithValue(tenantId);
            update.Parameters.AddWithValue(planId);
            update.Parameters.AddWithValue((short)completed.Status);
            update.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = SerializePlan(completed) });
            update.Parameters.AddWithValue(completed.CompletedAt!.Value);
            await update.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return completed;
        }
        catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            throw new DomainRuleException("assets.import_commit_conflict", "资产或设备状态已变化，请重新预检导入文件。");
        }
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private async ValueTask<long> GetCatalogueRevisionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        await using (var ensure = new NpgsqlCommand(
            "INSERT INTO asset_catalogues (tenant_id,revision) VALUES ($1,0) ON CONFLICT (tenant_id) DO NOTHING;",
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds })
        {
            ensure.Parameters.AddWithValue(tenantId);
            await ensure.ExecuteNonQueryAsync(cancellationToken);
        }

        var suffix = forUpdate ? " FOR UPDATE;" : ";";
        await using var select = new NpgsqlCommand(
            "SELECT revision FROM asset_catalogues WHERE tenant_id=$1" + suffix,
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        select.Parameters.AddWithValue(tenantId);
        return Convert.ToInt64(await select.ExecuteScalarAsync(cancellationToken));
    }

    private async ValueTask<bool> LockExpectedRevisionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        long expectedRevision,
        CancellationToken cancellationToken) =>
        await GetCatalogueRevisionAsync(connection, transaction, tenantId, true, cancellationToken) == expectedRevision;

    private async ValueTask AdvanceCatalogueAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "UPDATE asset_catalogues SET revision=revision+1 WHERE tenant_id=$1;",
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<AssetNode[]> ReadNodesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT id,tenant_id,parent_id,kind,code,name,description,rack_units,created_at,updated_at,revision
            FROM asset_nodes WHERE tenant_id=$1 ORDER BY kind,code;
            """,
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        var nodes = new List<AssetNode>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            nodes.Add(new AssetNode(
                reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                (AssetNodeKind)reader.GetInt16(3), reader.GetString(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9), reader.GetInt64(10)));
        }
        return nodes.ToArray();
    }

    private async ValueTask<AssetPlacement[]> ReadPlacementsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT tenant_id,device_id,node_id,start_unit,unit_height,created_at,updated_at,revision
            FROM asset_placements WHERE tenant_id=$1 ORDER BY node_id,start_unit NULLS FIRST,device_id;
            """,
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        var placements = new List<AssetPlacement>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            placements.Add(new AssetPlacement(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt64(7)));
        }
        return placements.ToArray();
    }

    private async ValueTask InsertNodeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        AssetNode node,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO asset_nodes
                (id,tenant_id,parent_id,kind,code,name,description,rack_units,created_at,updated_at,revision)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11);
            """,
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddNodeParameters(command, node);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask UpsertPlacementAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        AssetPlacement placement,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO asset_placements
                (tenant_id,device_id,node_id,start_unit,unit_height,created_at,updated_at,revision)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8)
            ON CONFLICT (tenant_id,device_id) DO UPDATE
            SET node_id=$3,start_unit=$4,unit_height=$5,updated_at=$7,revision=$8;
            """,
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        AddPlacementParameters(command, placement);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<AssetImportPlan?> LockImportPlanAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT payload::text FROM asset_import_plans WHERE tenant_id=$1 AND id=$2 FOR UPDATE;",
            connection, transaction)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(planId);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string json ? DeserializePlan(json) : null;
    }

    private static void AddNodeParameters(NpgsqlCommand command, AssetNode node)
    {
        command.Parameters.AddWithValue(node.Id);
        command.Parameters.AddWithValue(node.TenantId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)node.ParentId ?? DBNull.Value });
        command.Parameters.AddWithValue((short)node.Kind);
        command.Parameters.AddWithValue(node.Code);
        command.Parameters.AddWithValue(node.Name);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)node.Description ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)node.RackUnits ?? DBNull.Value });
        command.Parameters.AddWithValue(node.CreatedAt);
        command.Parameters.AddWithValue(node.UpdatedAt);
        command.Parameters.AddWithValue(node.Revision);
    }

    private static void AddNodeUpdateParameters(NpgsqlCommand command, AssetNode node, long expectedRevision)
    {
        command.Parameters.AddWithValue(node.TenantId);
        command.Parameters.AddWithValue(node.Id);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)node.ParentId ?? DBNull.Value });
        command.Parameters.AddWithValue(node.Code);
        command.Parameters.AddWithValue(node.Name);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Varchar, Value = (object?)node.Description ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)node.RackUnits ?? DBNull.Value });
        command.Parameters.AddWithValue(node.UpdatedAt);
        command.Parameters.AddWithValue(node.Revision);
        command.Parameters.AddWithValue(expectedRevision);
    }

    private static void AddPlacementParameters(NpgsqlCommand command, AssetPlacement placement)
    {
        command.Parameters.AddWithValue(placement.TenantId);
        command.Parameters.AddWithValue(placement.DeviceId);
        command.Parameters.AddWithValue(placement.NodeId);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)placement.StartUnit ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Integer, Value = (object?)placement.UnitHeight ?? DBNull.Value });
        command.Parameters.AddWithValue(placement.CreatedAt);
        command.Parameters.AddWithValue(placement.UpdatedAt);
        command.Parameters.AddWithValue(placement.Revision);
    }

    private static void AddPlanParameters(NpgsqlCommand command, AssetImportPlan plan)
    {
        command.Parameters.AddWithValue(plan.Id);
        command.Parameters.AddWithValue(plan.TenantId);
        command.Parameters.AddWithValue((short)plan.Status);
        command.Parameters.AddWithValue(plan.ExpectedCatalogueRevision);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = SerializePlan(plan) });
        command.Parameters.AddWithValue(plan.CreatedAt);
        command.Parameters.AddWithValue(plan.ExpiresAt);
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)plan.CompletedAt ?? DBNull.Value });
    }

    private static string SerializePlan(AssetImportPlan plan) => JsonSerializer.Serialize(plan, JsonOptions);

    private static AssetImportPlan DeserializePlan(string json) =>
        JsonSerializer.Deserialize<AssetImportPlan>(json, JsonOptions)
        ?? throw new InvalidOperationException("Stored asset import plan is invalid.");
}
