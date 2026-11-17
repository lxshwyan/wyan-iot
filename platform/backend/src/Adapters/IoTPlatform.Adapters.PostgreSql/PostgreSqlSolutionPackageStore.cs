using System.Text.Json;
using IoTPlatform.Modules.Solutions;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlSolutionPackageStore(PostgreSqlOptions options) : ISolutionPackageStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Columns = "id,tenant_id,kind,base_package_id,base_package_version,definition::text,digest_sha256,created_by,created_at";

    public async ValueTask<SolutionPackageRegistration> GetOrCreateAsync(
        SolutionPackageRegistration candidate,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using (var insert = new NpgsqlCommand(
            """
            INSERT INTO solution_packages
                (id,tenant_id,package_id,package_version,kind,base_package_id,base_package_version,definition,digest_sha256,created_by,created_at)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
            ON CONFLICT (tenant_id,package_id,package_version) DO NOTHING;
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds })
        {
            Add(insert, candidate);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        return await FindOnConnectionAsync(
            connection,
            candidate.TenantId,
            candidate.Definition.PackageId,
            candidate.Definition.Version,
            cancellationToken)
            ?? throw new InvalidOperationException("Solution package was not created.");
    }

    public async ValueTask<SolutionPackageRegistration?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        return await FindOnConnectionAsync(connection, tenantId, packageId, packageVersion, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<SolutionPackageRegistration>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM solution_packages WHERE tenant_id=$1 ORDER BY package_id,package_version DESC;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        var values = new List<SolutionPackageRegistration>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            values.Add(Read(reader));
        return values;
    }

    private async ValueTask<SolutionPackageRegistration?> FindOnConnectionAsync(
        NpgsqlConnection connection,
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM solution_packages WHERE tenant_id=$1 AND package_id=$2 AND package_version=$3;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(packageId);
        command.Parameters.AddWithValue(packageVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static SolutionPackageRegistration Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        (SolutionPackageKind)reader.GetInt16(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        JsonSerializer.Deserialize<SolutionPackageDefinition>(reader.GetString(5), JsonOptions)
            ?? throw new InvalidOperationException("Solution package definition is invalid."),
        reader.GetString(6),
        reader.GetString(7),
        reader.GetFieldValue<DateTimeOffset>(8));

    private static void Add(NpgsqlCommand command, SolutionPackageRegistration value)
    {
        command.Parameters.AddWithValue(value.Id);
        command.Parameters.AddWithValue(value.TenantId);
        command.Parameters.AddWithValue(value.Definition.PackageId);
        command.Parameters.AddWithValue(value.Definition.Version);
        command.Parameters.AddWithValue((short)value.Kind);
        command.Parameters.AddWithValue((object?)value.BasePackageId ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)value.BasePackageVersion ?? DBNull.Value);
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = JsonSerializer.Serialize(value.Definition, JsonOptions),
        });
        command.Parameters.AddWithValue(value.DigestSha256);
        command.Parameters.AddWithValue(value.CreatedBy);
        command.Parameters.AddWithValue(value.CreatedAt);
    }
}
