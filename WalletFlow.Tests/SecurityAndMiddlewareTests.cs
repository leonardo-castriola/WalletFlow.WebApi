using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WalletFlow.Api.Middleware;
using WalletFlow.Infrastructure;
using WalletFlow.Infrastructure.Observability;
using Xunit;

namespace WalletFlow.Tests;

public sealed class SecurityAndMiddlewareTests
{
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
    public void ForwardedHeadersEAllowedHostsRejeitamConfiguracoesInsegurasEmProducao()
    {
        var wildcardConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AllowedHosts"] = "*" })
            .Build();
        var prodEnvironment = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = Microsoft.Extensions.Hosting.Environments.Production
        };
        Assert.Throws<InvalidOperationException>(() =>
            DependencyInjection.ValidateProductionAllowedHosts(wildcardConfig, prodEnvironment));

        var explicitHostConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "api.walletflow.exemplo.com;walletflow.exemplo.com",
                ["ForwardedHeaders:KnownProxies:0"] = "172.28.0.10",
                ["ForwardedHeaders:KnownNetworks:0"] = "172.28.0.0/24"
            })
            .Build();
        DependencyInjection.ValidateProductionAllowedHosts(explicitHostConfig, prodEnvironment);

        var services = new ServiceCollection();
        DependencyInjection.AddWalletFlowForwardedHeaders(services, explicitHostConfig);
        using var provider = services.BuildServiceProvider();
        var options = provider
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>()
            .Value;

        Assert.Contains(System.Net.IPAddress.Parse("172.28.0.10"), options.KnownProxies);
        Assert.Contains(System.Net.IPNetwork.Parse("172.28.0.0/24"), options.KnownIPNetworks);
    }

    [Fact]
    public void ForwardedHeadersConfiaEmProxyGerenciadoQuandoHabilitado()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Hosting:TrustProxyHeaders"] = "true"
            })
            .Build();

        var services = new ServiceCollection();
        DependencyInjection.AddWalletFlowForwardedHeaders(services, config);
        using var provider = services.BuildServiceProvider();
        var options = provider
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>()
            .Value;

        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
        Assert.Null(options.ForwardLimit);
    }

    [Fact]
    public async Task CorrelationIdMiddlewarePropagaHeaderSeguroERejeitaValorInseguro()
    {
        var validContext = new DefaultHttpContext();
        validContext.Request.Headers[CorrelationIdMiddleware.HeaderName] = "corr-12345-abc";
        var middleware = new CorrelationIdMiddleware(_ => Task.CompletedTask, NullLogger<CorrelationIdMiddleware>.Instance);

        await middleware.InvokeAsync(validContext);
        Assert.Equal("corr-12345-abc", validContext.TraceIdentifier);

        var unsafeContext = new DefaultHttpContext { TraceIdentifier = "trace-original" };
        unsafeContext.Request.Headers[CorrelationIdMiddleware.HeaderName] = "bad\r\nheader";
        await middleware.InvokeAsync(unsafeContext);
        Assert.NotEqual("bad\r\nheader", unsafeContext.TraceIdentifier);
    }

    [Fact]
    public async Task BrevoEmailSenderEnviaPayloadComESemAnexoESelecaoNoDiFunciona()
    {
        var requests = new List<(HttpRequestMessage Request, string Body)>();
        var statusToReturn = System.Net.HttpStatusCode.Created;
        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct);
            requests.Add((req, body));
            return new HttpResponseMessage(statusToReturn) { Content = new StringContent("{\"messageId\":\"abc\"}") };
        });
        var factory = new SingleClientFactory(new HttpClient(handler));
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:Brevo:ApiKey"] = "xkeysib-test-key",
                ["Email:Brevo:From"] = "remetente@walletflow.test"
            })
            .Build();

        var sender = new WalletFlow.Infrastructure.Email.BrevoEmailSender(
            factory, config, NullLogger<WalletFlow.Infrastructure.Email.BrevoEmailSender>.Instance);

        await sender.SendAsync("destino@walletflow.test", "Recuperar senha", "<p>Link</p>");
        Assert.Single(requests);
        Assert.Equal("xkeysib-test-key", Assert.Single(requests[0].Request.Headers.GetValues("api-key")));
        Assert.Contains("remetente@walletflow.test", requests[0].Body);
        Assert.Contains("destino@walletflow.test", requests[0].Body);
        Assert.DoesNotContain("\"attachment\"", requests[0].Body);

        var pdfBytes = new byte[] { 0x25, 0x50, 0x44, 0x46 };
        await sender.SendAsync(
            "destino@walletflow.test",
            "Extrato PDF",
            "<p>Anexo</p>",
            [new WalletFlow.Application.Abstractions.EmailAttachment("extrato.pdf", "application/pdf", pdfBytes)]);
        Assert.Equal(2, requests.Count);
        Assert.Contains("\"attachment\"", requests[1].Body);
        Assert.Contains("extrato.pdf", requests[1].Body);
        Assert.Contains(Convert.ToBase64String(pdfBytes), requests[1].Body);

        statusToReturn = System.Net.HttpStatusCode.Unauthorized;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync("destino@walletflow.test", "Falha", "<p>Erro</p>"));

        var env = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment
        {
            EnvironmentName = Microsoft.Extensions.Hosting.Environments.Development,
            ContentRootPath = Path.GetTempPath()
        };
        var brevoServices = new ServiceCollection();
        brevoServices.AddLogging();
        var brevoConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Data Source=:memory:",
                ["Email:Brevo:ApiKey"] = "xkeysib-test-key",
                ["Email:Brevo:From"] = "remetente@walletflow.test"
            })
            .Build();
        brevoServices.AddSingleton<IConfiguration>(brevoConfig);
        brevoServices.AddWalletFlowInfrastructure(brevoConfig, env);
        using (var sp = brevoServices.BuildServiceProvider())
        using (var scope = sp.CreateScope())
        {
            Assert.IsType<WalletFlow.Infrastructure.Email.BrevoEmailSender>(
                scope.ServiceProvider.GetRequiredService<WalletFlow.Application.Abstractions.IEmailSender>());
        }

        var smtpServices = new ServiceCollection();
        smtpServices.AddLogging();
        var smtpConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Data Source=:memory:"
            })
            .Build();
        smtpServices.AddSingleton<IConfiguration>(smtpConfig);
        smtpServices.AddWalletFlowInfrastructure(smtpConfig, env);
        using (var sp = smtpServices.BuildServiceProvider())
        using (var scope = sp.CreateScope())
        {
            Assert.IsType<WalletFlow.Infrastructure.Email.SmtpEmailSender>(
                scope.ServiceProvider.GetRequiredService<WalletFlow.Application.Abstractions.IEmailSender>());
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
