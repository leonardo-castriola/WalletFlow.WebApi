using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace WalletFlow.IntegrationTests;

public sealed class OperationalEndpointTests
{
    private const string ApiKey = "integration-test-api-key";
    private const string JwtSigningKey = "integration-test-jwt-signing-key-32-bytes-minimum";

    [Fact]
    public async Task HealthEndpointsLiveReadyEHealthRespondemComCorrelationId()
    {
        await using var factory = new WalletFlowApiFactory();
        using var client = factory.CreateClient();

        using var liveReq = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        liveReq.Headers.Add("X-Correlation-ID", "corr-live-test");
        using var liveResp = await client.SendAsync(liveReq);
        Assert.Equal(HttpStatusCode.OK, liveResp.StatusCode);
        Assert.Equal("corr-live-test", Assert.Single(liveResp.Headers.GetValues("X-Correlation-ID")));

        using var readyResp = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, readyResp.StatusCode);
        Assert.Equal("Healthy", await readyResp.Content.ReadAsStringAsync());

        using var aliasResp = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, aliasResp.StatusCode);
    }

    [Fact]
    public async Task ImportacaoRejeitaArquivoAcimaDeCincoMegabytes()
    {
        await using var factory = new WalletFlowApiFactory();
        await factory.CriarUsuarioAsync("u-upload");
        using var client = CreateAuthenticatedClient(factory, "u-upload");

        var payload = new byte[(5 * 1024 * 1024) + 128];
        Array.Fill(payload, (byte)'a');

        using var formulario = new MultipartFormDataContent();
        using var arquivo = new ByteArrayContent(payload);
        arquivo.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        formulario.Add(arquivo, "arquivo", "grande.csv");

        using var resposta = await client.PostAsync("/api/Transacao/importacao/previa", formulario);
        Assert.True(
            resposta.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge,
            $"Esperava 400 ou 413 para arquivo > 5 MB, mas recebeu {(int)resposta.StatusCode}.");
    }

    [Fact]
    public async Task RateLimitingBloqueiaRequisicoesAcimaDoLimiteCom429()
    {
        await using var limitedFactory = new WalletFlowApiFactory(permitLimit: 2);
        await limitedFactory.CriarUsuarioAsync("u-rate");
        using var client = CreateAuthenticatedClient(limitedFactory, "u-rate");

        using var r1 = await client.GetAsync("/api/Transacao/saldo");
        using var r2 = await client.GetAsync("/api/Transacao/saldo");
        using var r3 = await client.GetAsync("/api/Transacao/saldo");

        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, r3.StatusCode);
    }

    private static HttpClient CreateAuthenticatedClient(WalletFlowApiFactory factory, string userId)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-API-Key", ApiKey);
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSigningKey)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            "WalletFlow",
            "WalletFlow.Api",
            [new Claim(JwtRegisteredClaimNames.Sub, userId)],
            DateTime.UtcNow,
            DateTime.UtcNow.AddMinutes(3),
            credentials);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        return client;
    }
}
