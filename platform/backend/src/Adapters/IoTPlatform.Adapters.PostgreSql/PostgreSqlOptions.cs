namespace IoTPlatform.Adapters.PostgreSql;

public sealed class PostgreSqlOptions(string connectionString, int commandTimeoutSeconds = 30)
{
    public string ConnectionString { get; } = connectionString;

    public int CommandTimeoutSeconds { get; } = commandTimeoutSeconds;

    public PostgreSqlOptions Validate()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new InvalidOperationException(
                "PostgreSQL 持久化需要配置 ConnectionStrings:PlatformDatabase。");
        }

        if (CommandTimeoutSeconds is < 1 or > 300)
        {
            throw new InvalidOperationException(
                "Persistence:CommandTimeoutSeconds 必须在 1 到 300 之间。");
        }

        return this;
    }
}
