using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace WalletFlow.Infrastructure.Persistence;

public sealed class SqliteConcurrencyConnectionInterceptor(int busyTimeoutMs = 5000) : DbConnectionInterceptor
{
    private readonly int _busyTimeoutMs = busyTimeoutMs > 0
        ? busyTimeoutMs
        : throw new ArgumentOutOfRangeException(nameof(busyTimeoutMs), "Database:SqliteBusyTimeoutMs deve ser maior que zero.");

    public int BusyTimeoutMs => _busyTimeoutMs;

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout = {_busyTimeoutMs};";
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout = {_busyTimeoutMs};";
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
