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
}
