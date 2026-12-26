using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace WalletFlow.Infrastructure.Persistence;

public enum DatabaseProviderKind
{
    Sqlite,
    PostgreSql
}

public sealed record ResolvedDatabaseConnection(DatabaseProviderKind Provider, string ConnectionString);

public static class DatabaseConnectionResolver
{
    public static ResolvedDatabaseConnection Resolve(IConfiguration configuration, string contentRootPath)
    {
        var raw = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(raw))
            raw = configuration["DATABASE_URL"];

        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("ConnectionStrings:DefaultConnection (ou DATABASE_URL) não foi configurada.");

        var trimmed = raw.Trim();
        var explicitProvider = configuration["Database:Provider"]?.Trim();
        var isPostgres = IsPostgreSql(explicitProvider, trimmed);

        if (isPostgres)
            return new ResolvedDatabaseConnection(DatabaseProviderKind.PostgreSql, NormalizePostgreSqlConnectionString(trimmed));

        var sqliteBuilder = new SqliteConnectionStringBuilder(trimmed);
        if (!string.IsNullOrWhiteSpace(sqliteBuilder.DataSource) &&
            !string.Equals(sqliteBuilder.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase) &&
            !Path.IsPathRooted(sqliteBuilder.DataSource))
        {
            sqliteBuilder.DataSource = Path.GetFullPath(Path.Combine(contentRootPath, sqliteBuilder.DataSource));
        }

        return new ResolvedDatabaseConnection(DatabaseProviderKind.Sqlite, sqliteBuilder.ConnectionString);
    }

    public static string NormalizePostgreSqlConnectionString(string connectionString)
    {
        var trimmed = connectionString.Trim();
        if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            var kvBuilder = new NpgsqlConnectionStringBuilder(trimmed);
            if (kvBuilder.Timeout == 15)
                kvBuilder.Timeout = 15;
            return kvBuilder.ConnectionString;
        }

        var uri = new Uri(trimmed);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            SslMode = SslMode.Require,
            Timeout = 15,
            CommandTimeout = 30
        };

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var separatorIndex = uri.UserInfo.IndexOf(':');
            if (separatorIndex >= 0)
            {
                builder.Username = Uri.UnescapeDataString(uri.UserInfo[..separatorIndex]);
                builder.Password = Uri.UnescapeDataString(uri.UserInfo[(separatorIndex + 1)..]);
            }
            else
            {
                builder.Username = Uri.UnescapeDataString(uri.UserInfo);
            }
        }

        if (!string.IsNullOrEmpty(uri.Query))
        {
            foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eqIndex = part.IndexOf('=');
                if (eqIndex <= 0)
                    continue;

                var key = Uri.UnescapeDataString(part[..eqIndex]).Trim().ToLowerInvariant();
                var value = Uri.UnescapeDataString(part[(eqIndex + 1)..]).Trim();

                switch (key)
                {
                    case "sslmode":
                        builder.SslMode = ParseSslMode(value);
                        break;
                    case "channel_binding":
                        builder.ChannelBinding = ParseChannelBinding(value);
                        break;
                    case "pooling" when bool.TryParse(value, out var pooling):
                        builder.Pooling = pooling;
                        break;
                    case "timeout" when int.TryParse(value, out var timeout) && timeout > 0:
                        builder.Timeout = timeout;
                        break;
                    case "commandtimeout" when int.TryParse(value, out var cmdTimeout) && cmdTimeout > 0:
                        builder.CommandTimeout = cmdTimeout;
                        break;
                }
            }
        }

        return builder.ConnectionString;
    }

    private static bool IsPostgreSql(string? explicitProvider, string connectionString)
    {
        if (!string.IsNullOrWhiteSpace(explicitProvider))
        {
            return explicitProvider.Equals("PostgreSQL", StringComparison.OrdinalIgnoreCase)
                || explicitProvider.Equals("Postgres", StringComparison.OrdinalIgnoreCase)
                || explicitProvider.Equals("Npgsql", StringComparison.OrdinalIgnoreCase);
        }

        return connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            || connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
            || connectionString.Contains("Host=", StringComparison.OrdinalIgnoreCase)
            || connectionString.Contains("Server=", StringComparison.OrdinalIgnoreCase);
    }

    private static SslMode ParseSslMode(string value) =>
        value.ToLowerInvariant() switch
        {
            "disable" => SslMode.Disable,
            "allow" => SslMode.Allow,
            "prefer" => SslMode.Prefer,
            "require" => SslMode.Require,
            "verify-ca" => SslMode.VerifyCA,
            "verify-full" => SslMode.VerifyFull,
            _ => SslMode.Require
        };

    private static ChannelBinding ParseChannelBinding(string value) =>
        value.ToLowerInvariant() switch
        {
            "disable" => ChannelBinding.Disable,
            "prefer" => ChannelBinding.Prefer,
            "require" => ChannelBinding.Require,
            _ => ChannelBinding.Prefer
        };
}
