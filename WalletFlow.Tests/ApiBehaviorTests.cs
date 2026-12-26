using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WalletFlow.Api.Controllers;
using WalletFlow.Infrastructure;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Domain.Entities;
using WalletFlow.Domain.Enums;
using WalletFlow.Api.Middleware;
using WalletFlow.Application.Abstractions;
using WalletFlow.Application.Services;
using WalletFlow.Infrastructure.Repositories;
using Xunit;
using System.Security.Claims;

namespace WalletFlow.Tests;

public sealed class ApiBehaviorTests
{
    [Fact]
    public async Task FiltrosSaoAplicadosAntesDaPaginacaoEOrdenadosDoMaisNovo()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var data = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
        context.Users.Add(new WalletUser { Id = "user-1", UserName = "user-1" });
        await context.SaveChangesAsync();
        context.Transacoes.AddRange(
            new Transacao { UserId = "user-1", Descricao = "Receita 1", Valor = 10, Tipo = TipoTransacao.Receita, DataCadastro = data },
            new Transacao { UserId = "user-1", Descricao = "Despesa", Valor = 2, Tipo = TipoTransacao.Despesa, DataCadastro = data.AddDays(1) },
            new Transacao { UserId = "user-1", Descricao = "Receita 2", Valor = 20, Tipo = TipoTransacao.Receita, DataCadastro = data.AddDays(2) },
            new Transacao { UserId = "user-1", Descricao = "Receita fora do período", Valor = 30, Tipo = TipoTransacao.Receita, DataCadastro = data.AddDays(5) });
        await context.SaveChangesAsync();

        var repository = new EfTransacaoRepository(context);
        var service = new TransacaoService(repository, new FinanceiroService(context), new ExtratoImportador());
        var controller = new TransacaoController(service);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "user-1")], "Test"))
            }
        };
        var action = await controller.ObterFiltrado(TipoTransacao.Receita, data, data.AddDays(3), page: 2, pageSize: 1);
        var result = Assert.IsType<OkObjectResult>(action.Result);
        var page = Assert.IsType<WalletFlow.Application.DTOs.ResultadoPaginadoDto<WalletFlow.Application.DTOs.TransacaoRespostaDto>>(result.Value);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.TotalPages);
        Assert.Single(page.Items);
        Assert.Equal("Receita 1", page.Items[0].Descricao);

        var primeiraPaginaAction = await controller.ObterFiltrado(
            TipoTransacao.Receita, data, data.AddDays(3), page: 1, pageSize: 1);
        var primeiraPaginaResult = Assert.IsType<OkObjectResult>(primeiraPaginaAction.Result);
        var primeiraPagina = Assert.IsType<WalletFlow.Application.DTOs.ResultadoPaginadoDto<WalletFlow.Application.DTOs.TransacaoRespostaDto>>(primeiraPaginaResult.Value);
        Assert.Equal("Receita 2", Assert.Single(primeiraPagina.Items).Descricao);
    }

    [Fact]
    public async Task MiddlewareRetornaErroSeguroSemExporExcecao()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var middleware = new GlobalExceptionMiddleware(
            _ => throw new InvalidOperationException("segredo interno"),
            NullLogger<GlobalExceptionMiddleware>.Instance);

        await middleware.InvokeAsync(context);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        var body = await reader.ReadToEndAsync();
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Contains("Erro interno do servidor", body);
        Assert.DoesNotContain("segredo interno", body);
    }

    [Fact]
    public async Task HealthCheckRetornaHealthyQuandoBancoAcessivel()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var healthCheck = new WalletDatabaseHealthCheck(context);
        var result = await healthCheck.CheckHealthAsync(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext());

        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task BackupERestauracaoSqlitePreservamDadosComModoWalAtivo()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"WalletFlow.BackupTest.{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var sourceDb = Path.Combine(tempDir, "source.db");
            var backupDb = Path.Combine(tempDir, "backup.db.enc");
            var restoredDb = Path.Combine(tempDir, "restored.db");
            const string passphrase = "chave-de-criptografia-de-backup-teste-segura";

            var sourceOptions = new DbContextOptionsBuilder<WalletDbContext>()
                .UseSqlite($"Data Source={sourceDb}")
                .Options;
            await using (var context = new WalletDbContext(sourceOptions))
            {
                await context.Database.EnsureCreatedAsync();
                await context.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
                context.Users.Add(new WalletUser { Id = "u-backup", UserName = "u-backup" });
                context.Transacoes.Add(new Transacao
                {
                    UserId = "u-backup",
                    Descricao = "Receita protegida por backup",
                    Valor = 1234.56m,
                    Tipo = TipoTransacao.Receita,
                    DataCadastro = DateTimeOffset.UtcNow
                });
                await context.SaveChangesAsync();

                var checksum = await SqliteBackupService.CreateEncryptedBackupAsync(sourceDb, backupDb, passphrase);
                Assert.False(string.IsNullOrWhiteSpace(checksum));
                Assert.True(File.Exists($"{backupDb}.sha256"));

                await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() =>
                    SqliteBackupService.RestoreEncryptedBackupAsync(backupDb, restoredDb, "chave-incorreta-123456", checksum));

                await SqliteBackupService.RestoreEncryptedBackupAsync(backupDb, restoredDb, passphrase, checksum);
            }

            var restoredOptions = new DbContextOptionsBuilder<WalletDbContext>()
                .UseSqlite($"Data Source={restoredDb}")
                .Options;
            await using (var restoredContext = new WalletDbContext(restoredOptions))
            {
                var transacao = await restoredContext.Transacoes.SingleAsync();
                Assert.Equal("Receita protegida por backup", transacao.Descricao);
                Assert.Equal(1234.56m, transacao.Valor);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ForwardedHeadersEAllowedHostsRejeitamConfiguracoesInsegurasEmProducao()
    {
        var wildcardConfig = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowedHosts"] = "*" })
            .Build();
        var prodEnvironment = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = Microsoft.Extensions.Hosting.Environments.Production
        };
        Assert.Throws<InvalidOperationException>(() =>
            WalletFlow.Infrastructure.DependencyInjection.ValidateProductionAllowedHosts(wildcardConfig, prodEnvironment));

        var explicitHostConfig = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "api.walletflow.exemplo.com;walletflow.exemplo.com",
                ["ForwardedHeaders:KnownProxies:0"] = "172.28.0.10",
                ["ForwardedHeaders:KnownNetworks:0"] = "172.28.0.0/24"
            })
            .Build();
        WalletFlow.Infrastructure.DependencyInjection.ValidateProductionAllowedHosts(explicitHostConfig, prodEnvironment);

        var services = new ServiceCollection();
        WalletFlow.Infrastructure.DependencyInjection.AddWalletFlowForwardedHeaders(services, explicitHostConfig);
        using var provider = services.BuildServiceProvider();
        var options = provider
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>()
            .Value;

        Assert.Contains(System.Net.IPAddress.Parse("172.28.0.10"), options.KnownProxies);
        Assert.Contains(System.Net.IPNetwork.Parse("172.28.0.0/24"), options.KnownIPNetworks);
    }

    [Fact]
    public async Task ImportacaoConsultaApenasJanelaDeDatasComMargemDeUmDia()
    {
        var spyRepository = new SpyTransacaoRepository();
        var service = new TransacaoService(spyRepository, new NoOpFinanceiroService(), new ExtratoImportador());

        // Arquivo sem linhas validas nao deve consultar o banco
        var previaSemValidos = await service.AnalisarExtratoAsync("user-1", "invalido.csv", "Data;Descrição;Valor\ndata-ruim;Teste;10,00");
        Assert.Empty(previaSemValidos.Lancamentos);
        Assert.Empty(spyRepository.PeriodCalls);

        // Previa com intervalo 2026-10-10 .. 2026-10-20 consulta [2026-10-09, 2026-10-21]
        var csv = "Data;Descrição;Valor;Tipo\n2026-10-10;Mercado;50,00;Despesa\n2026-10-20;Salario;1000,00;Receita";
        await service.AnalisarExtratoAsync("user-1", "extrato.csv", csv);

        var chamadaPrevia = Assert.Single(spyRepository.PeriodCalls);
        Assert.Equal("user-1", chamadaPrevia.UserId);
        Assert.Equal(new DateTimeOffset(2026, 10, 9, 0, 0, 0, TimeSpan.Zero), chamadaPrevia.Inicio);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 0, 0, 0, TimeSpan.Zero), chamadaPrevia.Fim);

        // Confirmacao usa a mesma janela [min - 1 dia, max + 1 dia] e nunca chama ListarTodasAsync
        await service.ImportarExtratoAsync("user-1", new WalletFlow.Application.DTOs.ExtratoImportacaoConfirmacaoDto
        {
            Lancamentos =
            [
                new() { Descricao = "Mercado", Valor = 50m, Tipo = TipoTransacao.Despesa, Data = new DateTimeOffset(2026, 10, 10, 3, 0, 0, TimeSpan.FromHours(-3)) },
                new() { Descricao = "Salario", Valor = 1000m, Tipo = TipoTransacao.Receita, Data = new DateTimeOffset(2026, 10, 20, 0, 0, 0, TimeSpan.Zero) }
            ]
        });

        Assert.Equal(2, spyRepository.PeriodCalls.Count);
        var chamadaImportacao = spyRepository.PeriodCalls[1];
        Assert.Equal(new DateTimeOffset(2026, 10, 9, 6, 0, 0, TimeSpan.Zero), chamadaImportacao.Inicio);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 0, 0, 0, TimeSpan.Zero), chamadaImportacao.Fim);
    }

    [Fact]
    public async Task ListarPorPeriodoNoSqliteRetornaApenasJanelaEDetectaDuplicataNaBordaDoDiaUtc()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.EnsureCreatedAsync();

        context.Users.AddRange(
            new WalletUser { Id = "user-1", UserName = "user-1" },
            new WalletUser { Id = "user-2", UserName = "user-2" });
        await context.SaveChangesAsync();

        context.Transacoes.AddRange(
            new Transacao { UserId = "user-1", Descricao = "Antiga fora da janela", Valor = 10m, Tipo = TipoTransacao.Despesa, DataCadastro = new DateTimeOffset(2025, 1, 10, 12, 0, 0, TimeSpan.Zero) },
            new Transacao { UserId = "user-1", Descricao = "Café noturno", Valor = 25.50m, Tipo = TipoTransacao.Despesa, DataCadastro = new DateTimeOffset(2026, 10, 15, 23, 55, 0, TimeSpan.Zero) },
            new Transacao { UserId = "user-1", Descricao = "Futura fora da janela", Valor = 30m, Tipo = TipoTransacao.Despesa, DataCadastro = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero) },
            new Transacao { UserId = "user-2", Descricao = "Café noturno", Valor = 25.50m, Tipo = TipoTransacao.Despesa, DataCadastro = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero) });
        await context.SaveChangesAsync();

        var repository = new EfTransacaoRepository(context);
        var naJanela = await repository.ListarPorPeriodoAsync(
            "user-1",
            new DateTimeOffset(2026, 10, 14, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 10, 16, 0, 0, 0, TimeSpan.Zero));

        var unica = Assert.Single(naJanela);
        Assert.Equal("Café noturno", unica.Descricao);

        var service = new TransacaoService(repository, new FinanceiroService(context), new ExtratoImportador());
        var csv = "Data;Descrição;Valor;Tipo\n2026-10-15;Cafe noturno;25,50;Despesa\n2026-10-15;Padaria;12,00;Despesa";
        var previa = await service.AnalisarExtratoAsync("user-1", "extrato.csv", csv);

        Assert.Equal(1, previa.TotalDuplicados);
        Assert.True(previa.Lancamentos[0].Duplicada);
        Assert.False(previa.Lancamentos[1].Duplicada);
    }

    [Fact]
    public async Task MigracaoNormalizaDataCadastroUtcEUsaIndicesCompostosNosPlanosDeConsulta()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);

        // 1. Garante que o snapshot do EF Core esta sincronizado com o modelo
        Assert.False(context.Database.HasPendingModelChanges());

        // 2. Migra ate a versao anterior, insere datas em formatos legados e aplica a nova migracao
        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261107200000_AlertOnlyWhenMonthlyBudgetReached");

        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"AspNetUsers\" (\"Id\", \"UserName\", \"AccessFailedCount\", \"EmailConfirmed\", \"LockoutEnabled\", \"PhoneNumberConfirmed\", \"TwoFactorEnabled\") VALUES ('u-mig', 'u-mig', 0, 1, 0, 0, 0);");
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Transacoes\" (\"Descricao\", \"Valor\", \"Tipo\", \"DataCadastro\", \"UserId\") VALUES ('Legado com offset', '15.00', 0, '2026-10-15 22:30:00-03:00', 'u-mig');");
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Transacoes\" (\"Descricao\", \"Valor\", \"Tipo\", \"DataCadastro\", \"UserId\") VALUES ('Legado UTC espaco', '20.00', 1, '2026-10-15 10:00:00.1234567+00:00', 'u-mig');");

        await context.Database.MigrateAsync();

        // Verifica que os valores legados foram normalizados para UTC ISO-8601 de largura fixa
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT \"Descricao\", \"DataCadastro\" FROM \"Transacoes\" ORDER BY \"Id\";";
            await using var reader = await cmd.ExecuteReaderAsync();
            var rows = new Dictionary<string, string>();
            while (await reader.ReadAsync())
                rows[reader.GetString(0)] = reader.GetString(1);

            Assert.Equal("2026-10-16T01:30:00.0000000Z", rows["Legado com offset"]);
            Assert.Equal("2026-10-15T10:00:00.1230000Z", rows["Legado UTC espaco"]);
        }

        // 3. Verifica que novas insercoes via EF Core gravam no formato UTC normalizado
        var repository = new EfTransacaoRepository(context);
        await repository.AdicionarAsync(new Transacao
        {
            UserId = "u-mig",
            Descricao = "Nova com offset",
            Valor = 99.90m,
            Tipo = TipoTransacao.Receita,
            DataCadastro = new DateTimeOffset(2026, 10, 16, 21, 0, 0, TimeSpan.FromHours(-3))
        });

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT \"DataCadastro\" FROM \"Transacoes\" WHERE \"Descricao\" = 'Nova com offset';";
            var persisted = (string?)await cmd.ExecuteScalarAsync();
            Assert.Equal("2026-10-17T00:00:00.0000000Z", persisted);
        }

        // 4. Comprova via EXPLAIN QUERY PLAN que o SQLite usa os 3 indices (sem full table scan)
        static async Task<string> ExplainAsync(Microsoft.Data.Sqlite.SqliteConnection conn, string sql)
        {
            await using var explainCmd = conn.CreateCommand();
            explainCmd.CommandText = $"EXPLAIN QUERY PLAN {sql}";
            var lines = new List<string>();
            await using var r = await explainCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                lines.Add(r.GetString(3));
            return string.Join(" | ", lines);
        }

        var planUserDate = await ExplainAsync(connection,
            "SELECT * FROM \"Transacoes\" WHERE \"UserId\" = 'u-mig' AND \"DataCadastro\" >= '2026-10-15T00:00:00.0000000Z' AND \"DataCadastro\" <= '2026-10-17T00:00:00.0000000Z'");
        Assert.Contains("IX_Transacoes_UserId_DataCadastro", planUserDate);

        var planGlobalDate = await ExplainAsync(connection,
            "SELECT * FROM \"Transacoes\" WHERE \"DataCadastro\" >= '2026-10-01T00:00:00.0000000Z' AND \"DataCadastro\" < '2026-11-01T00:00:00.0000000Z'");
        Assert.Contains("IX_Transacoes_DataCadastro", planGlobalDate);

        var planUserOrderById = await ExplainAsync(connection,
            "SELECT * FROM \"Transacoes\" WHERE \"UserId\" = 'u-mig' ORDER BY \"Id\" DESC LIMIT 50");
        Assert.Contains("IX_Transacoes_UserId_Id", planUserOrderById);
        Assert.DoesNotContain("USE TEMP B-TREE", planUserOrderById);
    }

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
        // Simula envio interrompido no meio do SMTP (Pending) — nao deve duplicar no ciclo seguinte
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

        var dispatcher = new WalletFlow.Infrastructure.Reports.MonthlyFinancialReportDispatcher(
            context,
            emailSender,
            NullLogger<WalletFlow.Infrastructure.Reports.MonthlyFinancialReportDispatcher>.Instance);

        // Ciclo 1: u-ok envia (Pending -> Sent), u-pending pulado, u-flaky falha (1/3), u-fail falha (1/3)
        var sent1 = await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo");
        Assert.Equal(1, sent1);
        Assert.Equal(MonthlyReportDeliveryStatus.Pending, statusDuringSend);
        Assert.DoesNotContain("pending@walletflow.local", sentRecipients);

        // Ciclo 2: u-flaky recupera e envia (2/3), u-fail falha novamente (2/3), u-ok nao reenvia
        var sent2 = await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo");
        Assert.Equal(1, sent2);

        // Ciclo 3: u-fail esgota 3a tentativa
        var sent3 = await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo");
        Assert.Equal(0, sent3);

        // Ciclo 4: u-fail nao tenta mais (limite DefaultMaxAttempts = 3 atingido)
        var sent4 = await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo");
        Assert.Equal(0, sent4);
        Assert.Equal(3, failAttempts);

        var deliveries = await context.MonthlyReportDeliveries.AsNoTracking()
            .ToDictionaryAsync(d => d.UserId);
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

        const int totalUsers = 105; // maior que DefaultUserBatchSize (100)
        for (var i = 1; i <= totalUsers; i++)
        {
            var id = $"user-{i:D3}";
            context.Users.Add(new WalletUser { Id = id, UserName = id, Email = $"{id}@walletflow.local", EmailConfirmed = true });
        }
        await context.SaveChangesAsync();

        var sent = new List<string>();
        var dispatcher = new WalletFlow.Infrastructure.Reports.MonthlyFinancialReportDispatcher(
            context,
            new CallbackEmailSender((recipient, _, _, _) => { sent.Add(recipient); return Task.CompletedTask; }),
            NullLogger<WalletFlow.Infrastructure.Reports.MonthlyFinancialReportDispatcher>.Instance);

        var count = await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo");

        Assert.Equal(totalUsers, count);
        Assert.Equal(totalUsers, sent.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(0, await dispatcher.SendPendingReportsAsync(2026, 10, "America/Sao_Paulo"));
    }

    [Fact]
    public async Task InfraestruturaConfiguraSqliteBusyTimeoutEPersisteChavesDataProtection()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"WalletFlow.InfraTest.{Guid.NewGuid():N}");
        var keysDir = Path.Combine(tempDir, "dpkeys");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = $"Data Source={Path.Combine(tempDir, "test.db")}",
                    ["DataProtection:KeysDirectory"] = keysDir
                })
                .Build();
            var env = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
            {
                EnvironmentName = Microsoft.Extensions.Hosting.Environments.Production,
                ContentRootPath = tempDir
            };

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddWalletFlowDataProtection(config, env);
            services.AddWalletFlowInfrastructure(config, env);

            await using var provider = services.BuildServiceProvider();
            await using var scope = provider.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
            await context.Database.OpenConnectionAsync();
            try
            {
                await using var cmd = context.Database.GetDbConnection().CreateCommand();
                cmd.CommandText = "PRAGMA busy_timeout;";
                var timeout = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                Assert.Equal(5000, timeout);
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }

            // Proteger um payload grava a chave XML no diretorio configurado
            var dpProvider = provider.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>();
            var protector = dpProvider.CreateProtector("WalletFlow.Test");
            var protectedText = protector.Protect("payload-seguro");
            Assert.Equal("payload-seguro", protector.Unprotect(protectedText));
            Assert.NotEmpty(Directory.GetFiles(keysDir, "key-*.xml"));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class CallbackEmailSender(
        Func<string, string, string, CancellationToken, Task> onSend) : IEmailSender
    {
        public Task SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
            onSend(recipient, subject, htmlBody, cancellationToken);

        public Task SendAsync(string recipient, string subject, string htmlBody, IReadOnlyCollection<EmailAttachment> attachments, CancellationToken cancellationToken = default) =>
            onSend(recipient, subject, htmlBody, cancellationToken);
    }

    private sealed class SpyTransacaoRepository : ITransacaoRepository
    {
        public List<(string UserId, DateTimeOffset Inicio, DateTimeOffset Fim)> PeriodCalls { get; } = [];

        public Task<IReadOnlyList<Transacao>> ListarTodasAsync(string userId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("ListarTodasAsync não deveria ser chamado durante a importação.");

        public Task<IReadOnlyList<Transacao>> ListarPorPeriodoAsync(string userId, DateTimeOffset dataInicio, DateTimeOffset dataFim, CancellationToken cancellationToken = default)
        {
            PeriodCalls.Add((userId, dataInicio, dataFim));
            return Task.FromResult<IReadOnlyList<Transacao>>([]);
        }

        public Task<IReadOnlyList<WalletFlow.Application.DTOs.ResumoMensalTransacao>> ObterResumoMensalAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WalletFlow.Application.DTOs.ResumoMensalTransacao>>([]);

        public Task<(IReadOnlyList<Transacao> Items, int TotalCount)> ListarAsync(string userId, int page, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult<(IReadOnlyList<Transacao>, int)>(([], 0));

        public Task<(IReadOnlyList<Transacao> Items, int TotalCount)> FiltrarAsync(string userId, TipoTransacao? tipo, DateTimeOffset? dataInicio, DateTimeOffset? dataFim, int page, int pageSize, CancellationToken cancellationToken = default) =>
            Task.FromResult<(IReadOnlyList<Transacao>, int)>(([], 0));

        public Task<Transacao?> ObterAsync(string userId, int id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Transacao?>(null);

        public Task AdicionarAsync(Transacao transacao, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AdicionarVariosAsync(IReadOnlyCollection<Transacao> transacoes, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SalvarAlteracoesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ExcluirAsync(Transacao transacao, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoOpFinanceiroService : IFinanceiroService
    {
        public Task<decimal> CalcularSaldoConsolidadoAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(0m);
    }
}
