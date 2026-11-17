using IoTPlatform.BuildingBlocks.Application;
using Npgsql;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlExecutionLeaseClock(PostgreSqlOptions options) : IExecutionLeaseClock
{
    private DateTimeOffset? _reference;
    private long _timestamp;
    public async ValueTask<DateTimeOffset> UtcNowAsync(CancellationToken cancellationToken = default)
    {
        if (_reference is { } reference) return reference.Add(System.Diagnostics.Stopwatch.GetElapsedTime(_timestamp));
        await using var connection = new NpgsqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT clock_timestamp()", connection);
        var now = new DateTimeOffset((DateTime)(await command.ExecuteScalarAsync(cancellationToken))!);
        _reference = now; _timestamp = System.Diagnostics.Stopwatch.GetTimestamp(); return now;
    }
}
