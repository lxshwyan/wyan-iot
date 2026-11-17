using System.Text.Json;
using IoTPlatform.BuildingBlocks.Application;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlPlatformDocumentStore(PostgreSqlOptions options) : IPlatformDocumentStore
{
    private const string Columns = "id,tenant_id,kind,name,state,due_at,payload::text,revision,updated_at,parent_id";

    public async ValueTask<PlatformDocument?> FindAsync(Guid tenantId, string kind, Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand($"SELECT {Columns} FROM platform_documents WHERE tenant_id=$1 AND kind=$2 AND id=$3", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId); command.Parameters.AddWithValue(kind); command.Parameters.AddWithValue(id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<PlatformDocumentPage> QueryAsync(Guid? tenantId, string kind, PlatformDocumentQuery query, CancellationToken cancellationToken = default)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 1000 || query.Search?.Length > 200) throw new ArgumentOutOfRangeException(nameof(query));
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var columns = query.DataProjection switch
        {
            null => Columns,
            "Summary" => Columns.Replace("payload::text", "coalesce(payload->'summary','{}'::jsonb)::text", StringComparison.Ordinal),
            "None" => Columns.Replace("payload::text", "'{}'::text", StringComparison.Ordinal),
            _ => throw new ArgumentOutOfRangeException(nameof(query))
        };
        const string where = "kind=$1 AND ($2::uuid IS NULL OR tenant_id=$2) AND ($3::text IS NULL OR state=$3) AND ($4::timestamptz IS NULL OR due_at<=$4) AND ($5::text IS NULL OR strpos(lower(name),lower($5))>0) AND ($6::uuid IS NULL OR parent_id=$6) AND ($11::timestamptz IS NULL OR due_at >= $11) AND NOT (id=ANY($9::uuid[])) AND (parent_id IS NULL OR NOT (parent_id=ANY($10::uuid[])))";
        await using var command = new NpgsqlCommand($"WITH filtered AS MATERIALIZED (SELECT {columns} FROM platform_documents WHERE {where}) SELECT p.*,c.total FROM (SELECT count(*) AS total FROM filtered) c LEFT JOIN (SELECT * FROM filtered ORDER BY CASE WHEN $4::timestamptz IS NOT NULL THEN due_at END,updated_at DESC,id OFFSET $7 LIMIT $8) p ON TRUE;", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(kind);
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)tenantId ?? DBNull.Value });
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)query.State ?? DBNull.Value });
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)query.DueBefore?.ToUniversalTime() ?? DBNull.Value });
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)query.Search?.Trim() ?? DBNull.Value });
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)query.ParentId ?? DBNull.Value });
        command.Parameters.AddWithValue(checked((query.Page - 1) * query.PageSize)); command.Parameters.AddWithValue(query.PageSize);
        command.Parameters.AddWithValue(query.ExcludedIds?.ToArray() ?? Array.Empty<Guid>());
        command.Parameters.AddWithValue(query.ExcludedParentIds?.ToArray() ?? Array.Empty<Guid>());
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)query.DueAfter?.ToUniversalTime() ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<PlatformDocument>();
        var total = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            total = checked((int)reader.GetInt64(10));
            if (!reader.IsDBNull(0)) rows.Add(Read(reader));
        }
        return new(rows, total);
    }

    public async ValueTask<bool> TrySaveAsync(PlatformDocument document, long expectedRevision, CancellationToken cancellationToken = default)
    {
        document.Validate(expectedRevision);
        await using var connection = new NpgsqlConnection(options.ConnectionString); await connection.OpenAsync(cancellationToken);
        var sql = expectedRevision == 0
            ? "INSERT INTO platform_documents(id,tenant_id,kind,name,state,due_at,payload,revision,updated_at,parent_id) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10) ON CONFLICT DO NOTHING;"
            : "UPDATE platform_documents SET name=$4,state=$5,due_at=$6,payload=$7,revision=$8,updated_at=$9,parent_id=$10 WHERE id=$1 AND tenant_id=$2 AND kind=$3 AND revision=$11;";
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(document.Id); command.Parameters.AddWithValue(document.TenantId); command.Parameters.AddWithValue(document.Kind);
        command.Parameters.AddWithValue(document.Name); command.Parameters.AddWithValue(document.State);
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)document.DueAt?.ToUniversalTime() ?? DBNull.Value });
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = document.Data.GetRawText() });
        command.Parameters.AddWithValue(document.Revision); command.Parameters.AddWithValue(document.UpdatedAt.ToUniversalTime());
        command.Parameters.Add(new() { NpgsqlDbType = NpgsqlDbType.Uuid, Value = (object?)document.ParentId ?? DBNull.Value });
        if (expectedRevision > 0) command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async ValueTask<bool> TryDeleteAsync(Guid tenantId, string kind, Guid id, long expectedRevision, CancellationToken cancellationToken = default)
    {
        await using var connection = new NpgsqlConnection(options.ConnectionString); await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("DELETE FROM platform_documents WHERE tenant_id=$1 AND kind=$2 AND id=$3 AND revision=$4", connection) { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId); command.Parameters.AddWithValue(kind); command.Parameters.AddWithValue(id); command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static PlatformDocument Read(NpgsqlDataReader reader)
    {
        using var payload = JsonDocument.Parse(reader.GetString(6));
        return new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5), payload.RootElement.Clone(), reader.GetInt64(7), reader.GetFieldValue<DateTimeOffset>(8), reader.IsDBNull(9) ? null : reader.GetGuid(9));
    }
}
