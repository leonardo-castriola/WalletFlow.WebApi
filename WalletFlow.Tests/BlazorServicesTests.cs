using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using WalletFlow.Blazor.DTOs;
using WalletFlow.Blazor.Services;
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
        var meses = new List<PontoEvolucaoFinanceiraDto>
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

    private sealed class StubAuthStateProvider(ClaimsPrincipal user) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(user));
    }
}
