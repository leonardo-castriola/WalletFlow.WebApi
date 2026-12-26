
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using WalletFlow.Api.Middleware;
using WalletFlow.Api.Security;
using WalletFlow.Application.Abstractions;
using WalletFlow.Application.Services;
using WalletFlow.Infrastructure;
using WalletFlow.Infrastructure.Observability;
using WalletFlow.Infrastructure.Persistence;
using WalletFlow.Api.Background;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ConfigureWalletFlowLogging(builder.Environment);

// 1. REGISTRO DE SERVIÇOS
builder.Services.AddWalletFlowForwardedHeaders(builder.Configuration);
builder.Services.AddWalletFlowDataProtection(builder.Configuration, builder.Environment);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var permitLimit = builder.Configuration.GetValue("RateLimiting:PermitLimit", 120);
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        var partitionKey = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "anonymous";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// A API exige, na mesma chamada, a identidade assinada do usuário e a credencial do serviço Blazor.
builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = ApiKeyAuthenticationHandler.SchemeName;
        options.DefaultChallengeScheme = ApiKeyAuthenticationHandler.SchemeName;
    })
    .AddScheme<
        Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions,
        ApiKeyAuthenticationHandler>(
        ApiKeyAuthenticationHandler.SchemeName,
        _ => { })
    .AddScheme<
        Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions,
        UserJwtAuthenticationHandler>(
        UserJwtAuthenticationHandler.SchemeName,
        _ => { });

var apiUserPolicy = new AuthorizationPolicyBuilder(
        ApiKeyAuthenticationHandler.SchemeName,
        UserJwtAuthenticationHandler.SchemeName)
    .RequireAuthenticatedUser()
    .RequireClaim(ApiKeyAuthenticationHandler.ServiceClaimType, ApiKeyAuthenticationHandler.ServiceClaimValue)
    .RequireClaim(ClaimTypes.NameIdentifier)
    .Build();

// Todos os endpoints exigem a chave do serviço e um JWT válido vinculado ao usuário.
builder.Services.AddAuthorization(options =>
{
    options.DefaultPolicy = apiUserPolicy;
    options.FallbackPolicy = apiUserPolicy;
});

builder.Services.AddWalletFlowInfrastructure(builder.Configuration, builder.Environment);

// Casos de uso da aplicação
builder.Services.AddScoped<ITransacaoService, TransacaoService>();
builder.Services.AddSingleton<IExtratoImportador, ExtratoImportador>();
builder.Services.Configure<MonthlyReportScheduleOptions>(builder.Configuration.GetSection("Reports:Monthly"));
builder.Services.AddHostedService<MonthlyFinancialReportBackgroundService>();

// 2. CONSTRUÇÃO DA APLICAÇÃO
var app = builder.Build();

DependencyInjection.ValidateProductionAllowedHosts(app.Configuration, app.Environment);
var apiKey = app.Configuration["Authentication:ApiKey"];
var jwtSigningKey = app.Configuration["Authentication:Jwt:SigningKey"];
var jwtIssuer = app.Configuration["Authentication:Jwt:Issuer"];
var jwtAudience = app.Configuration["Authentication:Jwt:Audience"];

if (!app.Environment.IsDevelopment() &&
    string.IsNullOrWhiteSpace(apiKey))
{
    throw new InvalidOperationException(
        "Configure a chave da API na variável de ambiente " +
        "Authentication__ApiKey antes de iniciar fora de Development.");
}
if (string.IsNullOrWhiteSpace(jwtSigningKey) || Encoding.UTF8.GetByteCount(jwtSigningKey) < 32 ||
    string.IsNullOrWhiteSpace(jwtIssuer) || string.IsNullOrWhiteSpace(jwtAudience))
{
    throw new InvalidOperationException(
        "Configure Authentication:Jwt:SigningKey (pelo menos 32 bytes), Authentication:Jwt:Issuer e Authentication:Jwt:Audience. " +
        "Use a mesma chave no host Blazor e na API; em produção, configure-a por variável de ambiente ou gerenciador de segredos.");
}

await app.Services.ApplyWalletFlowMigrationsAsync();
await app.Services.SeedWalletFlowDemoDataAsync();

// 3. PIPELINE DE REQUISIÇÕES
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();

// Tratamento global de exceções
app.UseMiddleware<GlobalExceptionMiddleware>();

// Swagger habilitado por padrão em Development, ou explicitamente via Swagger:Enabled (ex.: demonstração em Docker)
var swaggerEnabled = app.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment());
if (swaggerEnabled)
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.RoutePrefix = "swagger");
}

// Cultura invariante
var supportedCultures = new[]
{
    CultureInfo.InvariantCulture
};

app.UseRequestLocalization(new RequestLocalizationOptions
{
    DefaultRequestCulture =
        new RequestCulture(CultureInfo.InvariantCulture),

    SupportedCultures = supportedCultures,
    SupportedUICultures = supportedCultures
});

// O perfil local usa HTTP; fora de Development a aplicação exige HTTPS.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

// Autenticação e autorização
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

// Health check, redirecionamento opcional para o Swagger e Controllers
if (swaggerEnabled)
{
    app.MapGet("/", () => Results.Redirect("/swagger"))
        .AllowAnonymous()
        .ExcludeFromDescription();
}
app.MapWalletFlowHealthEndpoints();
app.MapControllers();

app.Run();

public partial class Program { }
