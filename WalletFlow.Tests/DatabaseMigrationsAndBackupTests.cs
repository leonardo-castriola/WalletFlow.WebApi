using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WalletFlow.Domain.Entities;
using WalletFlow.Domain.Enums;
using WalletFlow.Infrastructure;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Repositories;
using Xunit;

namespace WalletFlow.Tests;

public sealed class DatabaseMigrationsAndBackupTests
{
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
    public async Task MigracaoNormalizaDataCadastroUtcEUsaIndicesCompostosNosPlanosDeConsulta()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);

        Assert.False(context.Database.HasPendingModelChanges());

        var migrator = context.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync("20261107200000_AlertOnlyWhenMonthlyBudgetReached");

        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"AspNetUsers\" (\"Id\", \"UserName\", \"AccessFailedCount\", \"EmailConfirmed\", \"LockoutEnabled\", \"PhoneNumberConfirmed\", \"TwoFactorEnabled\") VALUES ('u-mig', 'u-mig', 0, 1, 0, 0, 0);");
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Transacoes\" (\"Descricao\", \"Valor\", \"Tipo\", \"DataCadastro\", \"UserId\") VALUES ('Legado com offset', '15.00', 0, '2026-10-15 22:30:00-03:00', 'u-mig');");
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO \"Transacoes\" (\"Descricao\", \"Valor\", \"Tipo\", \"DataCadastro\", \"UserId\") VALUES ('Legado UTC espaco', '20.00', 1, '2026-10-15 10:00:00.1234567+00:00', 'u-mig');");

        await context.Database.MigrateAsync();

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

            var dpProvider = provider.GetRequiredService<IDataProtectionProvider>();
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

    [Fact]
    public void InfraestruturaResolveUrlNeonPostgresEGeraDdlValidoParaTodasAsTabelas()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DATABASE_URL"] = "postgresql://neondb_owner:s3nh%40Forte@ep-demo-1234.us-east-2.aws.neon.tech/neondb?sslmode=require&channel_binding=require"
            })
            .Build();

        var resolved = DatabaseConnectionResolver.Resolve(config, Path.GetTempPath());
        Assert.Equal(DatabaseProviderKind.PostgreSql, resolved.Provider);

        var npgsqlBuilder = new Npgsql.NpgsqlConnectionStringBuilder(resolved.ConnectionString);
        Assert.Equal("ep-demo-1234.us-east-2.aws.neon.tech", npgsqlBuilder.Host);
        Assert.Equal("neondb", npgsqlBuilder.Database);
        Assert.Equal("neondb_owner", npgsqlBuilder.Username);
        Assert.Equal("s3nh@Forte", npgsqlBuilder.Password);
        Assert.Equal(Npgsql.SslMode.Require, npgsqlBuilder.SslMode);
        Assert.Equal(Npgsql.ChannelBinding.Require, npgsqlBuilder.ChannelBinding);

        var env = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = Microsoft.Extensions.Hosting.Environments.Development,
            ContentRootPath = Path.GetTempPath()
        };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWalletFlowInfrastructure(config, env);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        Assert.True(context.Database.IsNpgsql());

        var ddl = context.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE \"AspNetUsers\"", ddl);
        Assert.Contains("CREATE TABLE \"Transacoes\"", ddl);
        Assert.Contains("CREATE TABLE \"OrcamentosMensais\"", ddl);
        Assert.Contains("CREATE TABLE \"MonthlyReportDeliveries\"", ddl);
        Assert.Contains("IX_Transacoes_UserId_DataCadastro", ddl);
        Assert.Contains("IX_OrcamentosMensais_UserId_Ano_Mes", ddl);
        Assert.Contains("IX_MonthlyReportDeliveries_UserId_Year_Month", ddl);
    }

    [Fact]
    public async Task DemoDataSeederCriaUsuarioETransacoesDeJaneiroAteHojeSemDuplicar()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.MigrateAsync();

        var fuso = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        var agoraAgosto = new DateTimeOffset(2026, 8, 14, 15, 0, 0, TimeSpan.Zero);

        var inseridasPrimeiraVez = await DemoDataSeeder.SeedAsync(
            context,
            DemoDataSeeder.DefaultEmail,
            DemoDataSeeder.DefaultPassword,
            agoraAgosto,
            fuso);

        Assert.InRange(inseridasPrimeiraVez, 80, 96);

        var usuario = await context.Users.SingleAsync(u => u.Email == DemoDataSeeder.DefaultEmail);
        Assert.True(usuario.EmailConfirmed);
        Assert.False(string.IsNullOrWhiteSpace(usuario.NomeCompleto));
        Assert.Equal("52998224725", usuario.Cpf);
        var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<WalletUser>();
        Assert.Equal(
            Microsoft.AspNetCore.Identity.PasswordVerificationResult.Success,
            hasher.VerifyHashedPassword(usuario, usuario.PasswordHash!, DemoDataSeeder.DefaultPassword));

        var transacoes = await context.Transacoes.AsNoTracking()
            .Where(t => t.UserId == usuario.Id)
            .ToListAsync();
        Assert.Equal(inseridasPrimeiraVez, transacoes.Count);
        Assert.All(transacoes, t => Assert.True(t.DataCadastro <= agoraAgosto));

        var porMes = transacoes
            .GroupBy(t => TimeZoneInfo.ConvertTime(t.DataCadastro, fuso).Month)
            .ToDictionary(g => g.Key, g => g.ToList());
        Assert.Equal(8, porMes.Count);
        for (var mes = 1; mes <= 8; mes++)
        {
            Assert.True(porMes.TryGetValue(mes, out var lista));
            Assert.InRange(lista.Count, 10, 12);
            Assert.Contains(lista, t => t.Tipo == TipoTransacao.Receita);
            Assert.Contains(lista, t => t.Tipo == TipoTransacao.Despesa);
        }

        var orcamento = await context.OrcamentosMensais.SingleAsync(o => o.UserId == usuario.Id && o.Ano == 2026 && o.Mes == 8);
        Assert.Equal(6000m, orcamento.Limite);

        // Idempotência: segunda execução no mesmo mês não duplica nada
        var inseridasSegundaVez = await DemoDataSeeder.SeedAsync(
            context,
            DemoDataSeeder.DefaultEmail,
            DemoDataSeeder.DefaultPassword,
            agoraAgosto,
            fuso);
        Assert.Equal(0, inseridasSegundaVez);

        // Virada de mês: popula apenas o mês novo (setembro)
        var agoraSetembro = new DateTimeOffset(2026, 9, 5, 14, 0, 0, TimeSpan.Zero);
        var inseridasSetembro = await DemoDataSeeder.SeedAsync(
            context,
            DemoDataSeeder.DefaultEmail,
            DemoDataSeeder.DefaultPassword,
            agoraSetembro,
            fuso);
        Assert.InRange(inseridasSetembro, 10, 12);
    }
}
