using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WalletFlow.Domain.Entities;
using WalletFlow.Domain.Enums;

namespace WalletFlow.Infrastructure.Persistence;

public static class DemoDataSeeder
{
    public const string DefaultEmail = "demo@walletflow.app";
    public const string DefaultPassword = "WalletFlow#Demo2026!";

    public static async Task SeedWalletFlowDemoDataAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetService<IConfiguration>();
        if (configuration is null || !configuration.GetValue("DemoSeed:Enabled", false))
            return;

        if (!configuration.GetValue("Database:AutoMigrate", true))
            return;

        var dbContext = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
        var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("WalletFlow.DemoDataSeeder");
        var timeZoneId = configuration["Filters:TimeZoneId"] ?? "America/Sao_Paulo";
        var email = configuration["DemoSeed:Email"];
        if (string.IsNullOrWhiteSpace(email))
            email = DefaultEmail;
        var password = configuration["DemoSeed:Password"];
        if (string.IsNullOrWhiteSpace(password))
            password = DefaultPassword;

        var inserted = await SeedAsync(
            dbContext,
            email.Trim(),
            password,
            DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById(timeZoneId),
            cancellationToken);

        logger?.LogInformation(
            "Seed de demonstração verificado para {DemoEmail}: {InsertedCount} novas transações criadas.",
            email.Trim(),
            inserted);
    }

    public static async Task<int> SeedAsync(
        WalletDbContext dbContext,
        string email,
        string password,
        DateTimeOffset nowUtc,
        TimeZoneInfo timeZone,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = email.Trim().ToUpperInvariant();
        var user = await dbContext.Users
            .SingleOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);

        if (user is null)
        {
            user = new WalletUser
            {
                Id = Guid.NewGuid().ToString(),
                UserName = email.Trim(),
                NormalizedUserName = normalizedEmail,
                Email = email.Trim(),
                NormalizedEmail = normalizedEmail,
                EmailConfirmed = true,
                PhoneNumber = "(21) 99876-5432",
                PhoneNumberConfirmed = true,
                LockoutEnabled = true,
                SecurityStamp = Guid.NewGuid().ToString("N"),
                ConcurrencyStamp = Guid.NewGuid().ToString("N"),
                NomeCompleto = "Visitante",
                Genero = "Masculino",
                Cpf = "52998224725",
                EnderecoCep = "20040002",
                EnderecoLogradouro = "Avenida Rio Branco",
                EnderecoNumero = "156",
                EnderecoComplemento = "Sala 802",
                EnderecoBairro = "Centro",
                EnderecoCidade = "Rio de Janeiro",
                EnderecoEstado = "RJ"
            };

            var hasher = new PasswordHasher<WalletUser>();
            user.PasswordHash = hasher.HashPassword(user, password);

            dbContext.Users.Add(user);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        else if (string.Equals(user.NomeCompleto, "Leonardo Demo", StringComparison.OrdinalIgnoreCase))
        {
            user.NomeCompleto = "Visitante";
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, timeZone);
        var year = nowLocal.Year;

        var existingDates = await dbContext.Transacoes.AsNoTracking()
            .Where(t => t.UserId == user.Id)
            .Select(t => t.DataCadastro)
            .ToListAsync(cancellationToken);

        var populatedMonths = existingDates
            .Select(dt => TimeZoneInfo.ConvertTime(dt, timeZone))
            .Where(dt => dt.Year == year)
            .Select(dt => dt.Month)
            .ToHashSet();

        var newTransactions = new List<Transacao>();
        for (var month = 1; month <= nowLocal.Month; month++)
        {
            if (populatedMonths.Contains(month))
                continue;

            var templates = BuildMonthTemplates(month);
            var isCurrentMonth = month == nowLocal.Month;
            var daysInMonth = DateTime.DaysInMonth(year, month);

            foreach (var item in templates)
            {
                var day = isCurrentMonth
                    ? ScaleDayToCurrentMonth(item.Day, nowLocal.Day)
                    : Math.Min(item.Day, daysInMonth);

                var localDateTime = new DateTime(year, month, day, item.Hour, item.Minute, 0, DateTimeKind.Unspecified);
                var utcDateTime = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(localDateTime, timeZone), TimeSpan.Zero);

                if (utcDateTime > nowUtc)
                    utcDateTime = nowUtc.AddMinutes(-Math.Max(5, (28 - item.Day) * 2));

                newTransactions.Add(new Transacao
                {
                    UserId = user.Id,
                    Descricao = item.Descricao,
                    Valor = item.Valor,
                    Tipo = item.Tipo,
                    DataCadastro = utcDateTime
                });
            }
        }

        if (newTransactions.Count > 0)
        {
            dbContext.Transacoes.AddRange(newTransactions);
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        var hasBudgetForCurrentMonth = await dbContext.OrcamentosMensais.AsNoTracking()
            .AnyAsync(b => b.UserId == user.Id && b.Ano == year && b.Mes == nowLocal.Month, cancellationToken);

        if (!hasBudgetForCurrentMonth)
        {
            dbContext.OrcamentosMensais.Add(new OrcamentoMensal
            {
                UserId = user.Id,
                Ano = year,
                Mes = nowLocal.Month,
                Limite = 6000m,
                Modo = "valor"
            });
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return newTransactions.Count;
    }

    private static int ScaleDayToCurrentMonth(int templateDay, int maxDay)
    {
        if (maxDay <= 1)
            return 1;
        if (maxDay >= 28)
            return Math.Min(templateDay, maxDay);

        var scaled = 1 + (int)Math.Floor((templateDay - 1) * (maxDay - 1) / 27.0);
        return Math.Clamp(scaled, 1, maxDay);
    }

    private static IReadOnlyList<SeedTransactionTemplate> BuildMonthTemplates(int month)
    {
        // Variação orgânica mês a mês (10 a 12 transações por mês)
        var salary = month >= 7 ? 7200.00m : 6800.00m;
        var market = 760.00m + ((month * 53) % 190);
        var power = month is 1 or 2 or 3 or 12 ? 265.00m + (month * 3) : 185.00m + (month * 6);
        var condo = 485.00m + ((month % 3) * 14.50m);
        var dining = 310.00m + ((month * 47) % 210);
        var transport = 235.00m + ((month * 29) % 95);
        var yieldAmount = 120.00m + (month * 14.50m);

        var items = new List<SeedTransactionTemplate>
        {
            new(1, 9, 15, "Salário mensal", salary, TipoTransacao.Receita),
            new(3, 10, 30, "Aluguel apartamento", 1850.00m, TipoTransacao.Despesa),
            new(5, 11, 20, "Condomínio e taxas", condo, TipoTransacao.Despesa),
            new(7, 18, 40, "Supermercado mensal", market, TipoTransacao.Despesa),
            new(10, 8, 45, "Energia elétrica", power, TipoTransacao.Despesa),
            new(12, 13, 10, "Internet fibra e celular", 169.90m, TipoTransacao.Despesa),
            new(16, 10, 0, "Plano de saúde", 590.00m, TipoTransacao.Despesa),
            new(19, 19, 30, "Restaurantes e delivery", dining, TipoTransacao.Despesa),
            new(21, 8, 15, "Transporte e mobilidade", transport, TipoTransacao.Despesa),
            new(24, 17, 25, "Academia e assinaturas", 224.70m, TipoTransacao.Despesa)
        };

        if (month % 2 == 1)
        {
            items.Add(new(14, 15, 0, "Freelance consultoria .NET", 950.00m + (month * 55m), TipoTransacao.Receita));
        }
        else
        {
            items.Add(new(26, 16, 10, "Farmácia e cuidados pessoais", 125.00m + (month * 9.50m), TipoTransacao.Despesa));
        }

        // 12ª transação em meses selecionados para variar naturalmente entre 10 e 12 lançamentos
        switch (month)
        {
            case 2:
            case 7:
                // 11 lançamentos
                break;
            case 4:
                // 10 lançamentos (remove o 11º para variar entre 10, 11 e 12)
                items.RemoveAt(items.Count - 1);
                break;
            case 3:
                items.Add(new(27, 14, 0, "Manutenção notebook", 390.00m, TipoTransacao.Despesa));
                break;
            case 6:
                items.Add(new(25, 15, 45, "Viagem feriado", 620.00m, TipoTransacao.Despesa));
                break;
            case 11:
                items.Add(new(28, 9, 30, "1ª parcela 13º salário", 3600.00m, TipoTransacao.Receita));
                break;
            case 12:
                items.Add(new(20, 9, 30, "2ª parcela 13º salário", 2950.00m, TipoTransacao.Receita));
                break;
            default:
                items.Add(new(27, 11, 30, "Rendimentos CDB / Tesouro", yieldAmount, TipoTransacao.Receita));
                break;
        }

        return items
            .OrderBy(item => item.Day)
            .ThenBy(item => item.Hour)
            .ThenBy(item => item.Minute)
            .ToList();
    }

    private sealed record SeedTransactionTemplate(
        int Day,
        int Hour,
        int Minute,
        string Descricao,
        decimal Valor,
        TipoTransacao Tipo);
}
