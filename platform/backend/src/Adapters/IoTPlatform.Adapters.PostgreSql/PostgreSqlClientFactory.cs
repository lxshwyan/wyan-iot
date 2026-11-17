using SqlSugar;

namespace IoTPlatform.Adapters.PostgreSql;

internal static class PostgreSqlClientFactory
{
    public static ISqlSugarClient Create(PostgreSqlOptions options)
    {
        var client = new SqlSugarClient(new ConnectionConfig
        {
            ConnectionString = options.ConnectionString,
            DbType = DbType.PostgreSQL,
            InitKeyType = InitKeyType.Attribute,
            IsAutoCloseConnection = true,
            MoreSettings = new ConnMoreSettings
            {
                PgSqlIsAutoToLower = false,
            },
        });
        client.Ado.CommandTimeOut = options.CommandTimeoutSeconds;
        return client;
    }
}
