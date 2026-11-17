using System.Transactions;
using IoTPlatform.Modules.Telemetry;
using Npgsql;

namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlTelemetryWriteUnitOfWork(PostgreSqlOptions options) : ITelemetryWriteUnitOfWork
{
    public async ValueTask<T> ExecuteAsync<T>(Func<CancellationToken, ValueTask<T>> operation, CancellationToken cancellationToken)
    {
        if (!new NpgsqlConnectionStringBuilder(options.ConnectionString).Enlist)
            throw new InvalidOperationException("Atomic telemetry requires Npgsql Enlist=true.");
        cancellationToken.ThrowIfCancellationRequested();
        // Stores open/dispose sequentially with the same connection string. Npgsql reuses one enlisted
        // physical connection; no concurrent connections, external callbacks or distributed transaction.
        using var scope = new TransactionScope(TransactionScopeOption.RequiresNew,
            new TransactionOptions
            {
                IsolationLevel = IsolationLevel.ReadCommitted,
                Timeout = TimeSpan.FromSeconds(Math.Clamp(options.CommandTimeoutSeconds * 2, 30, 300))
            },
            TransactionScopeAsyncFlowOption.Enabled);
        var result = await operation(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        scope.Complete();
        return result;
    }
}
