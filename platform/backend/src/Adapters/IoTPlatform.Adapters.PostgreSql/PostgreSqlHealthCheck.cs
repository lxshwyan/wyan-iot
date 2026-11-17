using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace IoTPlatform.Adapters.PostgreSql;

internal sealed class PostgreSqlHealthCheck(PostgreSqlOptions options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(options.ConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT 1", connection)
            {
                CommandTimeout = options.CommandTimeoutSeconds,
            };
            await command.ExecuteScalarAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL 连接不可用。", exception);
        }
    }
}
