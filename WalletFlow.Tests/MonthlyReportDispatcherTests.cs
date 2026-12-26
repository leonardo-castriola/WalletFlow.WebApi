using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using WalletFlow.Application.Abstractions;
using WalletFlow.Domain.Entities;
using WalletFlow.Domain.Enums;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Reports;
using Xunit;

namespace WalletFlow.Tests;

public sealed class MonthlyReportDispatcherTests
{
    [Fact]
    public async Task RelatorioMensalRegistraPendingAntesDoEnvioRespeitaRetryELimitaTentativas()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.MigrateAsync();

        context.Users.AddRange(
            new WalletUser { Id = "u-ok", UserName = "u-ok", Email = "ok@walletflow.local", EmailConfirmed = true },
            new WalletUser { Id = "u-pending", UserName = "u-pending", Email = "pending@walletflow.local", EmailConfirmed = true },
            new WalletUser { Id = "u-flaky", UserName = "u-flaky", Email = "flaky@walletflow.local", EmailConfirmed = true },
            new WalletUser { Id = "u-fail", UserName = "u-fail", Email = "fail@walletflow.local", EmailConfirmed = true });
        await context.SaveChangesAsync();

        context.Transacoes.Add(new Transacao
        {
            UserId = "u-ok",
            Descricao = "Receita mensal",
            Valor = 500m,
            Tipo = TipoTransacao.Receita,
            DataCadastro = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero)
        });
        context.MonthlyReportDeliveries.Add(new MonthlyReportDelivery
        {
            UserId = "u-pending",
            Year = 2026,
            Month = 10,
            Status = MonthlyReportDeliveryStatus.Pending,
            AttemptCount = 1,
            LastAttemptAtUtc = DateTimeOffset.UtcNow,
            SentAtUtc = DateTimeOffset.MinValue
        });
        await context.SaveChangesAsync();

        string? statusDuringSend = null;
        var flakyAttempts = 0;
        var failAttempts = 0;
        var sentRecipients = new List<string>();

        var emailSender = new CallbackEmailSender(async (recipient, _, _, ct) =>
        {
            if (recipient == "ok@walletflow.local")
            {
                await using var checkContext = new WalletDbContext(options);
                statusDuringSend = await checkContext.MonthlyReportDeliveries.AsNoTracking()
                    .Where(d => d.UserId == "u-ok" && d.Year == 2026 && d.Month == 10)
                    .Select(d => d.Status)
                    .SingleOrDefaultAsync(ct);
                sentRecipients.Add(recipient);
                return;
            }
            if (recipient == "flaky@walletflow.local")
            {
                flakyAttempts++;
                if (flakyAttempts == 1)
                    throw new InvalidOperationException("SMTP temporariamente indisponível");
                sentRecipients.Add(recipient);
                return;
            }
            if (recipient == "fail@walletflow.local")
            {
                failAttempts++;
                throw new InvalidOperationException("Caixa postal inexistente");
            }
            sentRecipients.Add(recipient);
        });

        var dispatcher = new MonthlyFinancialReportDispatcher(
            context,
            emailSender,
            NullLogger<MonthlyFinancialReportDispatcher>.Instance);

        Assert.Equal(1, await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo"));
        Assert.Equal(MonthlyReportDeliveryStatus.Pending, statusDuringSend);
        Assert.DoesNotContain("pending@walletflow.local", sentRecipients);

        Assert.Equal(1, await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo"));
        Assert.Equal(0, await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo"));
        Assert.Equal(0, await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo"));
        Assert.Equal(3, failAttempts);

        var deliveries = await context.MonthlyReportDeliveries.AsNoTracking().ToDictionaryAsync(d => d.UserId);
        Assert.Equal(MonthlyReportDeliveryStatus.Sent, deliveries["u-ok"].Status);
        Assert.Equal(1, deliveries["u-ok"].AttemptCount);
        Assert.Equal(MonthlyReportDeliveryStatus.Sent, deliveries["u-flaky"].Status);
        Assert.Equal(2, deliveries["u-flaky"].AttemptCount);
        Assert.Null(deliveries["u-flaky"].LastError);
        Assert.Equal(MonthlyReportDeliveryStatus.Failed, deliveries["u-fail"].Status);
        Assert.Equal(3, deliveries["u-fail"].AttemptCount);
        Assert.Contains("Caixa postal inexistente", deliveries["u-fail"].LastError);
        Assert.Equal(MonthlyReportDeliveryStatus.Pending, deliveries["u-pending"].Status);
    }

    [Fact]
    public async Task RelatorioMensalPaginaMultiplosLotesDeUsuariosSemDuplicar()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.MigrateAsync();

        const int totalUsers = 105;
        for (var i = 1; i <= totalUsers; i++)
        {
            var id = $"user-{i:D3}";
            context.Users.Add(new WalletUser { Id = id, UserName = id, Email = $"{id}@walletflow.local", EmailConfirmed = true });
        }
        await context.SaveChangesAsync();

        var sent = new List<string>();
        var dispatcher = new MonthlyFinancialReportDispatcher(
            context,
            new CallbackEmailSender((recipient, _, _, _) => { sent.Add(recipient); return Task.CompletedTask; }),
            NullLogger<MonthlyFinancialReportDispatcher>.Instance);

        var count = await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo");

        Assert.Equal(totalUsers, count);
        Assert.Equal(totalUsers, sent.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(0, await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo"));
    }

    private sealed class CallbackEmailSender(
        Func<string, string, string, CancellationToken, Task> onSend) : IEmailSender
    {
        public Task SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            onSend(recipient, subject, htmlBody, cancellationToken);

        public Task SendAsync(string recipient, string subject, string htmlBody, IReadOnlyCollection<EmailAttachment> attachments, CancellationToken cancellationToken = default) =>
            onSend(recipient, subject, htmlBody, cancellationToken);
    }
}
