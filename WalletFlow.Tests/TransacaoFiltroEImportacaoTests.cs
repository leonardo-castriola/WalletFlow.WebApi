using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using WalletFlow.Api.Controllers;
using WalletFlow.Application.Abstractions;
using WalletFlow.Application.DTOs;
using WalletFlow.Application.Services;
using WalletFlow.Domain.Entities;
using WalletFlow.Domain.Enums;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Infrastructure.Repositories;
using Xunit;

namespace WalletFlow.Tests;

public sealed class TransacaoFiltroEImportacaoTests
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
        var controller = new TransacaoController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "user-1")], "Test"))
                }
            }
        };

        var action = await controller.ObterFiltrado(TipoTransacao.Receita, data, data.AddDays(3), page: 2, pageSize: 1);
        var result = Assert.IsType<OkObjectResult>(action.Result);
        var page = Assert.IsType<ResultadoPaginadoDto<TransacaoRespostaDto>>(result.Value);

        Assert.Equal(2, page.TotalCount);
        Assert.Equal(2, page.TotalPages);
        Assert.Single(page.Items);
        Assert.Equal("Receita 1", page.Items[0].Descricao);

        var primeiraPaginaAction = await controller.ObterFiltrado(
            TipoTransacao.Receita, data, data.AddDays(3), page: 1, pageSize: 1);
        var primeiraPaginaResult = Assert.IsType<OkObjectResult>(primeiraPaginaAction.Result);
        var primeiraPagina = Assert.IsType<ResultadoPaginadoDto<TransacaoRespostaDto>>(primeiraPaginaResult.Value);
        Assert.Equal("Receita 2", Assert.Single(primeiraPagina.Items).Descricao);
    }

    [Fact]
    public async Task ImportacaoConsultaApenasJanelaDeDatasComMargemDeUmDia()
    {
        var spyRepository = new SpyTransacaoRepository();
        var service = new TransacaoService(spyRepository, new NoOpFinanceiroService(), new ExtratoImportador());

        var previaSemValidos = await service.AnalisarExtratoAsync("user-1", "invalido.csv", "Data;Descrição;Valor\ndata-ruim;Teste;10,00");
        Assert.Empty(previaSemValidos.Lancamentos);
        Assert.Empty(spyRepository.PeriodCalls);

        var csv = "Data;Descrição;Valor;Tipo\n2026-10-10;Mercado;50,00;Despesa\n2026-10-20;Salario;1000,00;Receita";
        await service.AnalisarExtratoAsync("user-1", "extrato.csv", csv);

        var chamadaPrevia = Assert.Single(spyRepository.PeriodCalls);
        Assert.Equal("user-1", chamadaPrevia.UserId);
        Assert.Equal(new DateTimeOffset(2026, 10, 9, 0, 0, 0, TimeSpan.Zero), chamadaPrevia.Inicio);
        Assert.Equal(new DateTimeOffset(2026, 10, 21, 0, 0, 0, TimeSpan.Zero), chamadaPrevia.Fim);

        await service.ImportarExtratoAsync("user-1", new ExtratoImportacaoConfirmacaoDto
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
    public async Task ObterResumoMensalStreamingAgregaPorMesNoFusoConfigurado()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).Options;
        await using var context = new WalletDbContext(options);
        await context.Database.EnsureCreatedAsync();

        context.Users.Add(new WalletUser { Id = "u-resumo", UserName = "u-resumo" });
        await context.SaveChangesAsync();

        // 2026-10-01 01:30 UTC corresponde a 2026-09-30 22:30 em America/Sao_Paulo (setembro)
        context.Transacoes.AddRange(
            new Transacao { UserId = "u-resumo", Descricao = "Fim de setembro", Valor = 120.50m, Tipo = TipoTransacao.Receita, DataCadastro = new DateTimeOffset(2026, 10, 1, 1, 30, 0, TimeSpan.Zero) },
            new Transacao { UserId = "u-resumo", Descricao = "Despesa outubro", Valor = 45.25m, Tipo = TipoTransacao.Despesa, DataCadastro = new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero) },
            new Transacao { UserId = "u-resumo", Descricao = "Receita outubro", Valor = 300.00m, Tipo = TipoTransacao.Receita, DataCadastro = new DateTimeOffset(2026, 10, 20, 12, 0, 0, TimeSpan.Zero) });
        await context.SaveChangesAsync();

        var repository = new EfTransacaoRepository(context);
        var resumos = await repository.ObterResumoMensalAsync("u-resumo");

        Assert.Equal(2, resumos.Count);
        Assert.Equal(2026, resumos[0].Ano);
        Assert.Equal(9, resumos[0].Mes);
        Assert.Equal(120.50m, resumos[0].Receitas);
        Assert.Equal(0m, resumos[0].Despesas);

        Assert.Equal(2026, resumos[1].Ano);
        Assert.Equal(10, resumos[1].Mes);
        Assert.Equal(300.00m, resumos[1].Receitas);
        Assert.Equal(45.25m, resumos[1].Despesas);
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

        public Task<IReadOnlyList<ResumoMensalTransacao>> ObterResumoMensalAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ResumoMensalTransacao>>([]);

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
