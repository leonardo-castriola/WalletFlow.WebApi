using System.Data;
using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using WalletFlow.Application.Abstractions;
using WalletFlow.Domain.Enums;
using WalletFlow.Infrastructure.Persistence;

namespace WalletFlow.Infrastructure.Reports;

public sealed class MonthlyFinancialReportDispatcher(
    WalletDbContext context,
    IEmailSender emailSender,
    ILogger<MonthlyFinancialReportDispatcher> logger) : IMonthlyFinancialReportDispatcher
{
    public const int DefaultUserBatchSize = 100;
    public const int DefaultMaxAttempts = 3;
    private const int MaxErrorLength = 500;

    public async Task<int> SendPendingReportsAsync(
        int year,
        int month,
        string timeZoneId,
        CancellationToken cancellationToken = default)
    {
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var localStart = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Unspecified);
        var startUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart, timeZone), TimeSpan.Zero);
        var endUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localStart.AddMonths(1), timeZone), TimeSpan.Zero);
        var startIso = WalletDbContext.ToUtcIsoString(startUtc);
        var endIso = WalletDbContext.ToUtcIsoString(endUtc);
        var culture = CultureInfo.GetCultureInfo("pt-BR");
        var periodLabel = culture.TextInfo.ToTitleCase(localStart.ToString("MMMM 'de' yyyy", culture));

        var sentCount = 0;
        string? lastUserId = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var userQuery = context.Users.AsNoTracking()
                .Where(user => user.EmailConfirmed && user.Email != null && user.Email != "");
            if (lastUserId is not null)
                userQuery = userQuery.Where(user => string.Compare(user.Id, lastUserId) > 0);

            var batch = await userQuery
                .OrderBy(user => user.Id)
                .Select(user => new { user.Id, user.Email })
                .Take(DefaultUserBatchSize)
                .ToListAsync(cancellationToken);

            if (batch.Count == 0)
                break;

            lastUserId = batch[^1].Id;
            var batchIds = batch.Select(user => user.Id).ToList();

            var nonRetryableUserIds = (await context.MonthlyReportDeliveries.AsNoTracking()
                .Where(delivery =>
                    delivery.Year == year &&
                    delivery.Month == month &&
                    batchIds.Contains(delivery.UserId) &&
                    (delivery.Status != MonthlyReportDeliveryStatus.Failed || delivery.AttemptCount >= DefaultMaxAttempts))
                .Select(delivery => delivery.UserId)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var user in batch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (nonRetryableUserIds.Contains(user.Id))
                    continue;

                if (!await TryClaimDeliveryAsync(user.Id, year, month, cancellationToken))
                    continue;

                var totals = await LoadUserMonthlyTotalsAsync(user.Id, startIso, endIso, cancellationToken);
                var balance = totals.Incomes - totals.Expenses;
                var subject = $"Seu resumo financeiro de {periodLabel} - WalletFlow";
                var htmlBody = BuildHtml(periodLabel, totals, balance, culture);

                try
                {
                    await emailSender.SendAsync(user.Email!, subject, htmlBody, cancellationToken);
                    var sentAt = DateTimeOffset.UtcNow;
                    await context.MonthlyReportDeliveries
                        .Where(delivery =>
                            delivery.UserId == user.Id &&
                            delivery.Year == year &&
                            delivery.Month == month &&
                            delivery.Status == MonthlyReportDeliveryStatus.Pending)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(delivery => delivery.Status, MonthlyReportDeliveryStatus.Sent)
                            .SetProperty(delivery => delivery.SentAtUtc, sentAt)
                            .SetProperty(delivery => delivery.LastError, (string?)null),
                            cancellationToken);
                    sentCount++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception,
                        "Falha ao enviar o relatório financeiro de {Year}-{Month} para o usuário {UserId}.",
                        year, month, user.Id);
                    var errorSummary = Truncate(exception.Message, MaxErrorLength);
                    await context.MonthlyReportDeliveries
                        .Where(delivery =>
                            delivery.UserId == user.Id &&
                            delivery.Year == year &&
                            delivery.Month == month &&
                            delivery.Status == MonthlyReportDeliveryStatus.Pending)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(delivery => delivery.Status, MonthlyReportDeliveryStatus.Failed)
                            .SetProperty(delivery => delivery.LastError, errorSummary),
                            CancellationToken.None);
                }
            }

            if (batch.Count < DefaultUserBatchSize)
                break;
        }

        return sentCount;
    }

    private async Task<bool> TryClaimDeliveryAsync(string userId, int year, int month, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var inserted = context.Database.IsNpgsql()
            ? await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "MonthlyReportDeliveries"
                    ("UserId", "Year", "Month", "Status", "AttemptCount", "LastAttemptAtUtc", "SentAtUtc", "LastError")
                VALUES
                    ({userId}, {year}, {month}, {MonthlyReportDeliveryStatus.Pending}, 1, {now}, {DateTimeOffset.MinValue}, NULL)
                ON CONFLICT ("UserId", "Year", "Month") DO NOTHING
                """, cancellationToken)
            : await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT OR IGNORE INTO "MonthlyReportDeliveries"
                    ("UserId", "Year", "Month", "Status", "AttemptCount", "LastAttemptAtUtc", "SentAtUtc", "LastError")
                VALUES
                    ({userId}, {year}, {month}, {MonthlyReportDeliveryStatus.Pending}, 1, {now}, {DateTimeOffset.MinValue}, NULL)
                """, cancellationToken);

        if (inserted > 0)
            return true;

        var claimedRetry = await context.MonthlyReportDeliveries
            .Where(delivery =>
                delivery.UserId == userId &&
                delivery.Year == year &&
                delivery.Month == month &&
                delivery.Status == MonthlyReportDeliveryStatus.Failed &&
                delivery.AttemptCount < DefaultMaxAttempts)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(delivery => delivery.Status, MonthlyReportDeliveryStatus.Pending)
                .SetProperty(delivery => delivery.AttemptCount, delivery => delivery.AttemptCount + 1)
                .SetProperty(delivery => delivery.LastAttemptAtUtc, now)
                .SetProperty(delivery => delivery.LastError, (string?)null),
                cancellationToken);

        return claimedRetry > 0;
    }

    private async Task<ReportTotals> LoadUserMonthlyTotalsAsync(
        string userId,
        string startIso,
        string endIso,
        CancellationToken cancellationToken)
    {
        var connection = context.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;
        if (closeConnection)
            await connection.OpenAsync(cancellationToken);

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT \"Tipo\", \"Valor\" FROM \"Transacoes\" WHERE \"UserId\" = @userId AND \"DataCadastro\" >= @inicio AND \"DataCadastro\" < @fim";
            if (context.Database.CurrentTransaction is { } transaction)
                command.Transaction = transaction.GetDbTransaction();

            AddParameter(command, "@userId", DbType.String, userId);
            AddParameter(command, "@inicio", DbType.String, startIso);
            AddParameter(command, "@fim", DbType.String, endIso);

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var incomes = 0m;
            var expenses = 0m;
            var count = 0;

            while (await reader.ReadAsync(cancellationToken))
            {
                var tipo = (TipoTransacao)reader.GetInt32(0);
                var valor = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
                if (tipo == TipoTransacao.Receita)
                    incomes += valor;
                else
                    expenses += valor;
                count++;
            }

            return new ReportTotals(incomes, expenses, count);
        }
        finally
        {
            if (closeConnection)
                await connection.CloseAsync();
        }
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Erro desconhecido ao enviar e-mail.";
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static string BuildHtml(string periodLabel, ReportTotals totals, decimal balance, CultureInfo culture)
    {
        var safePeriod = HtmlEncoder.Default.Encode(periodLabel);
        return $"""
            <div style="font-family:Arial,sans-serif;color:#172b4d;max-width:600px;margin:auto">
              <h2>Resumo financeiro de {safePeriod}</h2>
              <p>Confira o consolidado das movimentações da sua conta no período.</p>
              <ul>
                <li>Receitas: <strong>{totals.Incomes.ToString("C", culture)}</strong></li>
                <li>Despesas: <strong>{totals.Expenses.ToString("C", culture)}</strong></li>
                <li>Saldo do período: <strong>{balance.ToString("C", culture)}</strong></li>
                <li>Movimentações: <strong>{totals.TransactionCount}</strong></li>
              </ul>
              <p>Este relatório considera a data de cadastro das movimentações.</p>
              <p>WalletFlow</p>
            </div>
            """;
    }

    private sealed record ReportTotals(decimal Incomes, decimal Expenses, int TransactionCount);
}
