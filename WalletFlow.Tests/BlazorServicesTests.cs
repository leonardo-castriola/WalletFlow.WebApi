using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Microsoft.JSInterop;
using QuestPDF.Infrastructure;
using WalletFlow.Application.DTOs;
using WalletFlow.Blazor.Components.Layout;
using WalletFlow.Blazor.DTOs;
using WalletFlow.Blazor.Services;
using WalletFlow.Infrastructure.Persistence;
using Xunit;

namespace WalletFlow.Tests;

public sealed class BlazorServicesTests
{
    private const string ValidSigningKey = "chave-jwt-de-teste-com-mais-de-32-bytes-seguros";

    [Fact]
    public async Task JwtUserTokenFactoryEmiteTokenHs256ValidoParaUsuarioAutenticado()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Jwt:SigningKey"] = ValidSigningKey,
                ["Authentication:Jwt:Issuer"] = "WalletFlow",
                ["Authentication:Jwt:Audience"] = "WalletFlow.Api"
            })
            .Build();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, "user-42")], "Identity"));
        var factory = new JwtUserTokenFactory(config, new StubAuthStateProvider(principal));

        var result = await factory.CreateTokenAsync();

        Assert.Equal("user-42", result.UserId);
        var handler = new JwtSecurityTokenHandler();
        var validated = handler.ValidateToken(
            result.Token,
            new TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ValidSigningKey)),
                ValidateIssuer = true,
                ValidIssuer = "WalletFlow",
                ValidateAudience = true,
                ValidAudience = "WalletFlow.Api",
                ValidateLifetime = true,
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256]
            },
            out var securityToken);

        Assert.Equal("user-42", validated.FindFirstValue(ClaimTypes.NameIdentifier) ?? validated.FindFirstValue(JwtRegisteredClaimNames.Sub));
        Assert.InRange(securityToken.ValidTo - securityToken.ValidFrom, TimeSpan.FromMinutes(2.9), TimeSpan.FromMinutes(3.1));
    }

    [Fact]
    public async Task JwtUserTokenFactoryRejeitaSessaoSemUsuarioOuChaveFraca()
    {
        var validConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Jwt:SigningKey"] = ValidSigningKey,
                ["Authentication:Jwt:Issuer"] = "WalletFlow",
                ["Authentication:Jwt:Audience"] = "WalletFlow.Api"
            })
            .Build();

        var anonymousFactory = new JwtUserTokenFactory(validConfig, new StubAuthStateProvider(new ClaimsPrincipal(new ClaimsIdentity())));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => anonymousFactory.CreateTokenAsync());

        var weakConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Jwt:SigningKey"] = "curta",
                ["Authentication:Jwt:Issuer"] = "WalletFlow",
                ["Authentication:Jwt:Audience"] = "WalletFlow.Api"
            })
            .Build();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-42")], "Identity"));
        var weakFactory = new JwtUserTokenFactory(weakConfig, new StubAuthStateProvider(principal));

        await Assert.ThrowsAsync<InvalidOperationException>(() => weakFactory.CreateTokenAsync());
    }

    [Fact]
    public void DashboardChartCalculatorCalculaSeriesFatiaEAgrupamentoDeHover()
    {
        var meses = new List<WalletFlow.Blazor.DTOs.PontoEvolucaoFinanceiraDto>
        {
            new(new DateOnly(2026, 9, 1), 1000m, 1000m, 0m),
            new(new DateOnly(2026, 10, 1), 3000m, 1500m, 1500m)
        };

        Assert.Equal(4000m, DashboardChartCalculator.TotalReceitasPeriodo(meses));
        Assert.Equal(25d, DashboardChartCalculator.PercentualReceita(meses, 1000m), precision: 2);
        Assert.StartsWith("conic-gradient(", DashboardChartCalculator.FatiaReceitasStyle(meses));
        Assert.EndsWith("100%)", DashboardChartCalculator.FatiaReceitasStyle(meses));
        Assert.Equal(100d, DashboardChartCalculator.AlturaDespesaPercentual(meses, 1500m), precision: 2);
        Assert.NotEmpty(DashboardChartCalculator.PontosAreaSaldo(meses));

        // Em setembro Receitas == Despesas (1000 == 1000), logo devem ser agrupadas no mesmo cluster de hover
        var gruposSetembro = DashboardChartCalculator.ObterGruposHoverFluxo(meses, meses[0], 0, 92);
        Assert.Equal(2, gruposSetembro.Count);
        Assert.Contains(gruposSetembro, g => g.Marcadores.Count == 2);
    }

    [Fact]
    public void ExtratoPdfGeneratorGeraPdfValidoComLancamentosEVazio()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var titular = new WalletUser
        {
            NomeCompleto = "Maria Teste",
            Email = "maria@walletflow.test",
            PhoneNumber = "(21) 99999-0000",
            Cpf = "52998224725",
            EnderecoLogradouro = "Rua Exemplo",
            EnderecoNumero = "42",
            EnderecoBairro = "Centro",
            EnderecoCidade = "Rio de Janeiro",
            EnderecoEstado = "RJ",
            EnderecoCep = "20040002"
        };
        var transacoes = new List<WalletFlow.Blazor.DTOs.TransacaoRespostaDto>
        {
            new() { Id = 1, Descricao = "Salário", Valor = 3000m, TipoFormatado = "Receita", DataCadastro = new DateTimeOffset(2026, 10, 5, 12, 0, 0, TimeSpan.Zero) },
            new() { Id = 2, Descricao = "Aluguel", Valor = 1200m, TipoFormatado = "Despesa", DataCadastro = new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero) }
        };

        var pdf = ExtratoPdfGenerator.Gerar(transacoes, titular, "Outubro/2026", "Todos", d => d);
        var pdfVazio = ExtratoPdfGenerator.Gerar([], titular, "Outubro/2026", "Todos", d => d);

        Assert.True(pdf.Length > 500);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfVazio, 0, 5));
    }

    [Fact]
    public async Task BudgetAlertNotifierEngoleFalhasDeSignalREJsSemQuebrarOperacao()
    {
        var notifier = new BudgetAlertNotifier(
            new FailingHubContext(),
            new FailingJsRuntime(),
            NullLogger<BudgetAlertNotifier>.Instance);

        await notifier.NotifyTransactionsUpdatedAsync("user-1");
        await notifier.NotifyBudgetAlertAsync("user-1", new AlertaOrcamentoDto(2026, 10, 100m, 120m, 120m));
    }

    [Fact]
    public async Task IdempotentGetRetryHandlerRetentaGetTransitorioENaoRetentaPost()
    {
        var getAttempts = 0;
        using var getInvoker = new HttpMessageInvoker(new IdempotentGetRetryHandler(NullLogger<IdempotentGetRetryHandler>.Instance)
        {
            InnerHandler = new StubHttpHandler(_ =>
            {
                getAttempts++;
                return getAttempts < 3
                    ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    : new HttpResponseMessage(HttpStatusCode.OK);
            })
        });

        using var getResp = await getInvoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://localhost/api/Transacao"), CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
        Assert.Equal(3, getAttempts);

        var postAttempts = 0;
        using var postInvoker = new HttpMessageInvoker(new IdempotentGetRetryHandler(NullLogger<IdempotentGetRetryHandler>.Instance)
        {
            InnerHandler = new StubHttpHandler(_ =>
            {
                postAttempts++;
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            })
        });

        using var postResp = await postInvoker.SendAsync(new HttpRequestMessage(HttpMethod.Post, "http://localhost/api/Transacao"), CancellationToken.None);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, postResp.StatusCode);
        Assert.Equal(1, postAttempts);
    }

    [Fact]
    public async Task SystemStatusServiceRetornaReadyComCacheCurtoEWakingQuandoApiIndisponivel()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddDbContext<WalletDbContext>(options => options.UseSqlite(connection));
        await using var provider = services.BuildServiceProvider();
        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.EnsureCreatedAsync();
        }

        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        var readyCalls = 0;
        var readyService = new SystemStatusService(
            new StubHttpClientFactory(() => new HttpClient(new StubHttpHandler(_ =>
            {
                readyCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }))
            { BaseAddress = new Uri("http://127.0.0.1:5250/") }),
            scopeFactory,
            NullLogger<SystemStatusService>.Instance);

        var first = await readyService.CheckAsync();
        var second = await readyService.CheckAsync();
        Assert.True(first.Ready);
        Assert.Equal("ready", first.Status);
        Assert.True(second.Ready);
        Assert.Equal(1, readyCalls); // segunda chamada servida do cache de 2s

        var wakingService = new SystemStatusService(
            new StubHttpClientFactory(() => new HttpClient(new StubHttpHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))
            { BaseAddress = new Uri("http://127.0.0.1:5250/") }),
            scopeFactory,
            NullLogger<SystemStatusService>.Instance);

        var waking = await wakingService.CheckAsync();
        Assert.False(waking.Ready);
        Assert.Equal("waking", waking.Status);
    }

    private sealed class StubHttpClientFactory(Func<HttpClient> factory) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => factory();
    }

    private sealed class StubAuthStateProvider(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(user));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class FailingHubContext : IHubContext<BudgetAlertsHub>
    {
        public IHubClients Clients => throw new InvalidOperationException("SignalR indisponível");
        public IGroupManager Groups => throw new InvalidOperationException("SignalR indisponível");
    }

    private sealed class FailingJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            throw new JSDisconnectedException("Circuito desconectado");

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new JSDisconnectedException("Circuito desconectado");
    }
}
