using Npgsql;

namespace IoTPlatform.Adapters.PostgreSql;

internal static class PostgreSqlExceptionMapper
{
    public static PostgresException? FindPostgresException(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
        {
            if (current is PostgresException postgresException)
            {
                return postgresException;
            }

            if (current.InnerException is null)
            {
                break;
            }
        }

        return null;
    }
}
