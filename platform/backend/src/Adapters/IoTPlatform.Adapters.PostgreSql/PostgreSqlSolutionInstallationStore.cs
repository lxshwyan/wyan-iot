using System.Text.Json;
using IoTPlatform.Modules.Solutions;
using Npgsql;
using NpgsqlTypes;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlSolutionInstallationStore(PostgreSqlOptions options) : ISolutionInstallationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Columns = "id,tenant_id,package_id,package_version,package_name,status,resources::text,last_error,revision,created_at,updated_at,completed_at,upgraded_from_version";

    public async ValueTask<SolutionInstallation> GetOrCreateAsync(
        SolutionInstallation candidate,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using (var command = new NpgsqlCommand(
            """
            INSERT INTO solution_installations
                (id,tenant_id,package_id,package_version,package_name,status,resources,last_error,revision,created_at,updated_at,completed_at,upgraded_from_version)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13)
            ON CONFLICT (tenant_id,package_id,package_version) DO NOTHING;
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds })
        {
            Add(command, candidate);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var select = new NpgsqlCommand(
            $"SELECT {Columns} FROM solution_installations WHERE tenant_id=$1 AND package_id=$2 AND package_version=$3;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        select.Parameters.AddWithValue(candidate.TenantId);
        select.Parameters.AddWithValue(candidate.PackageId);
        select.Parameters.AddWithValue(candidate.PackageVersion);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("Solution installation was not created.");
        }

        return Read(reader);
    }

    public async ValueTask<SolutionInstallation?> FindAsync(
        Guid tenantId,
        string packageId,
        string packageVersion,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM solution_installations WHERE tenant_id=$1 AND package_id=$2 AND package_version=$3;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        command.Parameters.AddWithValue(packageId);
        command.Parameters.AddWithValue(packageVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<SolutionInstallation>> ListAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            $"SELECT {Columns} FROM solution_installations WHERE tenant_id=$1 ORDER BY updated_at DESC;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(tenantId);
        var values = new List<SolutionInstallation>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            values.Add(Read(reader));
        }

        return values;
    }

    public async ValueTask<bool> TryUpdateAsync(
        SolutionInstallation installation,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE solution_installations
            SET package_name=$5,status=$6,resources=$7,last_error=$8,revision=$9,updated_at=$11,completed_at=$12,upgraded_from_version=$13
            WHERE id=$1 AND tenant_id=$2 AND revision=$14;
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        Add(command, installation);
        command.Parameters.AddWithValue(expectedRevision);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static SolutionInstallation Read(NpgsqlDataReader reader) => new(
        reader.GetGuid(0),
        reader.GetGuid(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(12) ? null : reader.GetString(12),
        (SolutionInstallationStatus)reader.GetInt16(5),
        JsonSerializer.Deserialize<SolutionInstalledResource[]>(reader.GetString(6), JsonOptions) ?? [],
        reader.IsDBNull(7) ? null : reader.GetString(7),
        reader.GetInt64(8),
        reader.GetFieldValue<DateTimeOffset>(9),
        reader.GetFieldValue<DateTimeOffset>(10),
        reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11));

    private static void Add(NpgsqlCommand command, SolutionInstallation installation)
    {
        command.Parameters.AddWithValue(installation.Id);
        command.Parameters.AddWithValue(installation.TenantId);
        command.Parameters.AddWithValue(installation.PackageId);
        command.Parameters.AddWithValue(installation.PackageVersion);
        command.Parameters.AddWithValue(installation.PackageName);
        command.Parameters.AddWithValue((short)installation.Status);
        command.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Jsonb,
            Value = JsonSerializer.Serialize(installation.Resources, JsonOptions),
        });
        command.Parameters.AddWithValue((object?)installation.LastError ?? DBNull.Value);
        command.Parameters.AddWithValue(installation.Revision);
        command.Parameters.AddWithValue(installation.CreatedAt);
        command.Parameters.AddWithValue(installation.UpdatedAt);
        command.Parameters.AddWithValue((object?)installation.CompletedAt ?? DBNull.Value);
        command.Parameters.AddWithValue((object?)installation.UpgradedFromVersion ?? DBNull.Value);
    }
}
