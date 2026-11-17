using IoTPlatform.Modules.Tenancy;
using Npgsql;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlIdentityDirectoryStore(PostgreSqlOptions options) : IIdentityDirectoryStore
{
    public async ValueTask ObserveAsync(
        IdentityDirectoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO identity_directory_entries (subject_id, display_name, first_seen_at, last_seen_at)
            VALUES ($1,$2,$3,$4)
            ON CONFLICT (subject_id) DO UPDATE
            SET display_name=EXCLUDED.display_name,last_seen_at=EXCLUDED.last_seen_at
            WHERE identity_directory_entries.display_name IS DISTINCT FROM EXCLUDED.display_name
               OR identity_directory_entries.last_seen_at < EXCLUDED.last_seen_at - INTERVAL '15 minutes';
            """,
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(entry.SubjectId);
        command.Parameters.AddWithValue(entry.DisplayName);
        command.Parameters.AddWithValue(entry.FirstSeenAt);
        command.Parameters.AddWithValue(entry.LastSeenAt);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async ValueTask<IdentityDirectoryEntry?> FindAsync(
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT subject_id,display_name,first_seen_at,last_seen_at FROM identity_directory_entries WHERE subject_id=$1;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        command.Parameters.AddWithValue(subjectId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<IdentityDirectoryEntry>> SearchAsync(
        string? query,
        int limit,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        await using var command = new NpgsqlCommand(
            hasQuery
                ? "SELECT subject_id,display_name,first_seen_at,last_seen_at FROM identity_directory_entries WHERE subject_id ILIKE $1 OR display_name ILIKE $1 ORDER BY last_seen_at DESC,display_name LIMIT $2;"
                : "SELECT subject_id,display_name,first_seen_at,last_seen_at FROM identity_directory_entries ORDER BY last_seen_at DESC,display_name LIMIT $1;",
            connection)
        { CommandTimeout = options.CommandTimeoutSeconds };
        if (hasQuery)
        {
            command.Parameters.AddWithValue($"%{query}%");
            command.Parameters.AddWithValue(limit);
        }
        else
        {
            command.Parameters.AddWithValue(limit);
        }

        var result = new List<IdentityDirectoryEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(Read(reader));
        }

        return result;
    }

    private async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static IdentityDirectoryEntry Read(NpgsqlDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetFieldValue<DateTimeOffset>(2),
        reader.GetFieldValue<DateTimeOffset>(3));
}
