using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using WalletFlow.Application.Abstractions;
using WalletFlow.Application.DTOs;
using WalletFlow.Domain.Entities;
using WalletFlow.Domain.Enums;
using WalletFlow.Infrastructure.Persistence;

namespace WalletFlow.Infrastructure.Repositories;

public sealed class EfTransacaoRepository : ITransacaoRepository
{
    private readonly WalletDbContext context;
    private readonly TimeZoneInfo timeZone;

    public EfTransacaoRepository(WalletDbContext context, IConfiguration? configuration = null)
    {
        this.context = context;
        timeZone = TimeZoneInfo.FindSystemTimeZoneById(configuration?["Filters:TimeZoneId"] ?? "America/Sao_Paulo");
    }

    public async Task<IReadOnlyList<ResumoMensalTransacao>> ObterResumoMensalAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var transacoes = await context.Transacoes.AsNoTracking()
            .Where(transacao => transacao.UserId == userId)
            .Select(transacao => new { transacao.DataCadastro, transacao.Tipo, transacao.Valor })
            .ToListAsync(cancellationToken);

        return transacoes
            .GroupBy(transacao =>
            {
                var dataLocal = TimeZoneInfo.ConvertTime(transacao.DataCadastro, timeZone);
                return (dataLocal.Year, dataLocal.Month);
            })
            .Select(grupo => new ResumoMensalTransacao
            {
                Ano = grupo.Key.Year,
                Mes = grupo.Key.Month,
                Receitas = grupo.Where(transacao => transacao.Tipo == TipoTransacao.Receita).Sum(transacao => transacao.Valor),
                Despesas = grupo.Where(transacao => transacao.Tipo == TipoTransacao.Despesa).Sum(transacao => transacao.Valor)
            })
            .OrderBy(resumo => resumo.Ano)
            .ThenBy(resumo => resumo.Mes)
            .ToList();
    }

    public async Task<(IReadOnlyList<Transacao> Items, int TotalCount)> ListarAsync(string userId, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var query = context.Transacoes.AsNoTracking().Where(t => t.UserId == userId);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(t => t.Id).Skip((int)((long)(page - 1) * pageSize)).Take(pageSize).ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<(IReadOnlyList<Transacao> Items, int TotalCount)> FiltrarAsync(string userId, TipoTransacao? tipo, DateTimeOffset? dataInicio, DateTimeOffset? dataFim, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var conditions = new List<string> { "\"UserId\" = @userId" };
        var parameters = new List<object> { new SqliteParameter("@userId", userId) };

        if (tipo.HasValue)
        {
            conditions.Add("\"Tipo\" = @tipo");
            parameters.Add(new SqliteParameter("@tipo", (int)tipo.Value));
        }
        if (dataInicio.HasValue)
        {
            conditions.Add("\"DataCadastro\" >= @inicio");
            parameters.Add(new SqliteParameter("@inicio", WalletDbContext.ToUtcIsoString(dataInicio.Value)));
        }
        if (dataFim.HasValue)
        {
            conditions.Add("\"DataCadastro\" <= @fim");
            parameters.Add(new SqliteParameter("@fim", WalletDbContext.ToUtcIsoString(dataFim.Value)));
        }

        var sql = $"SELECT * FROM \"Transacoes\" WHERE {string.Join(" AND ", conditions)}";
        var query = context.Transacoes.FromSqlRaw(sql, parameters.ToArray()).AsNoTracking();
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(t => t.Id).Skip((int)((long)(page - 1) * pageSize)).Take(pageSize).ToListAsync(cancellationToken);
        return (items, total);
    }

    public Task<Transacao?> ObterAsync(string userId, int id, CancellationToken cancellationToken = default) =>
        context.Transacoes.FirstOrDefaultAsync(t => t.Id == id && t.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<Transacao>> ListarTodasAsync(string userId, CancellationToken cancellationToken = default) =>
        await context.Transacoes.AsNoTracking().Where(t => t.UserId == userId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Transacao>> ListarPorPeriodoAsync(
        string userId,
        DateTimeOffset dataInicio,
        DateTimeOffset dataFim,
        CancellationToken cancellationToken = default)
    {
        var inicio = WalletDbContext.ToUtcIsoString(dataInicio);
        var fim = WalletDbContext.ToUtcIsoString(dataFim);
        return await context.Transacoes.FromSqlRaw(
                "SELECT * FROM \"Transacoes\" WHERE \"UserId\" = @userId AND \"DataCadastro\" >= @inicio AND \"DataCadastro\" <= @fim",
                new SqliteParameter("@userId", userId),
                new SqliteParameter("@inicio", inicio),
                new SqliteParameter("@fim", fim))
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task AdicionarAsync(Transacao transacao, CancellationToken cancellationToken = default)
    {
        context.Transacoes.Add(transacao);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task AdicionarVariosAsync(IReadOnlyCollection<Transacao> transacoes, CancellationToken cancellationToken = default)
    {
        context.Transacoes.AddRange(transacoes);
        await context.SaveChangesAsync(cancellationToken);
    }

    public Task SalvarAlteracoesAsync(CancellationToken cancellationToken = default) => context.SaveChangesAsync(cancellationToken);

    public async Task ExcluirAsync(Transacao transacao, CancellationToken cancellationToken = default)
    {
        context.Transacoes.Remove(transacao);
        await context.SaveChangesAsync(cancellationToken);
    }
}
