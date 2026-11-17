using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed record DatabaseMigrationReport(
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Pending);

public sealed class DatabaseMigrator(PostgreSqlOptions options)
{
    private const int MigrationLockId = 724195321;

    public Task<DatabaseMigrationReport> ApplyAsync(CancellationToken cancellationToken = default) =>
        RunAsync(apply: true, cancellationToken);

    public Task<DatabaseMigrationReport> CheckAsync(CancellationToken cancellationToken = default) =>
        RunAsync(apply: false, cancellationToken);

    private async Task<DatabaseMigrationReport> RunAsync(
        bool apply,
        CancellationToken cancellationToken)
    {
        var validatedOptions = options.Validate();
        var scripts = LoadScripts();
        var appliedNow = new List<string>();
        var pending = new List<string>();

        await using var dataSource = NpgsqlDataSource.Create(validatedOptions.ConnectionString);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteAsync(
            connection,
            transaction,
            $"SELECT pg_advisory_xact_lock({MigrationLockId});",
            validatedOptions.CommandTimeoutSeconds,
            cancellationToken);
        await ExecuteAsync(
            connection,
            transaction,
            """
            CREATE TABLE IF NOT EXISTS platform_schema_migrations (
                migration_id varchar(200) PRIMARY KEY,
                checksum char(64) NOT NULL,
                applied_at timestamp with time zone NOT NULL DEFAULT now()
            );
            """,
            validatedOptions.CommandTimeoutSeconds,
            cancellationToken);

        var applied = await ReadAppliedAsync(
            connection,
            transaction,
            validatedOptions.CommandTimeoutSeconds,
            cancellationToken);

        foreach (var script in scripts)
        {
            if (applied.TryGetValue(script.Id, out var existingChecksum))
            {
                if (!string.Equals(existingChecksum, script.Checksum, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"迁移 {script.Id} 已执行但校验值不同；已发布迁移不可修改。");
                }

                continue;
            }

            pending.Add(script.Id);
            if (!apply)
            {
                continue;
            }

            await ExecuteAsync(
                connection,
                transaction,
                script.Sql,
                validatedOptions.CommandTimeoutSeconds,
                cancellationToken);
            await RecordAppliedAsync(
                connection,
                transaction,
                script,
                validatedOptions.CommandTimeoutSeconds,
                cancellationToken);
            appliedNow.Add(script.Id);
        }

        if (apply)
        {
            await transaction.CommitAsync(cancellationToken);
            return new DatabaseMigrationReport(appliedNow, []);
        }

        await transaction.RollbackAsync(cancellationToken);
        return new DatabaseMigrationReport([], pending);
    }

    private static async Task<Dictionary<string, string>> ReadAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        int commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT migration_id, checksum FROM platform_schema_migrations ORDER BY migration_id;",
            connection,
            transaction)
        {
            CommandTimeout = commandTimeoutSeconds,
        };
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var applied = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(cancellationToken))
        {
            applied.Add(reader.GetString(0), reader.GetString(1).Trim());
        }

        return applied;
    }

    private static async Task RecordAppliedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        MigrationScript script,
        int commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO platform_schema_migrations (migration_id, checksum)
            VALUES ($1, $2);
            """,
            connection,
            transaction)
        {
            CommandTimeout = commandTimeoutSeconds,
        };
        command.Parameters.AddWithValue(script.Id);
        command.Parameters.AddWithValue(script.Checksum);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        int commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction)
        {
            CommandTimeout = commandTimeoutSeconds,
        };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static IReadOnlyList<MigrationScript> LoadScripts()
    {
        var assembly = typeof(DatabaseMigrator).Assembly;
        const string marker = ".Migrations.";
        return assembly.GetManifestResourceNames()
            .Where(name => name.Contains(marker, StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException($"无法读取迁移资源 {name}。");
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var sql = reader.ReadToEnd();
                var canonicalSql = sql.Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Replace('\r', '\n');
                var start = name.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
                var id = name[start..^4];
                var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalSql)))
                    .ToLowerInvariant();
                return new MigrationScript(id, sql, checksum);
            })
            .ToArray();
    }

    private sealed record MigrationScript(string Id, string Sql, string Checksum);
}
