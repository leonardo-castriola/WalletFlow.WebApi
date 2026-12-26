using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace WalletFlow.Blazor.Services;

public sealed record UserJwtToken(string UserId, string Token);

public sealed class JwtUserTokenFactory(
    IConfiguration configuration,
    AuthenticationStateProvider authenticationStateProvider)
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(3);

    public async Task<UserJwtToken> CreateTokenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var authenticationState = await authenticationStateProvider.GetAuthenticationStateAsync();
        var userId = authenticationState.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
            throw new UnauthorizedAccessException("É necessário entrar para acessar suas transações.");

        var signingKey = configuration["Authentication:Jwt:SigningKey"];
        var issuer = configuration["Authentication:Jwt:Issuer"];
        var audience = configuration["Authentication:Jwt:Audience"];
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32 ||
            string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience))
        {
            throw new InvalidOperationException("A configuração de autenticação JWT do host Blazor está incompleta.");
        }

        var now = DateTime.UtcNow;
        var signingCredentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer,
            audience,
            [new Claim(JwtRegisteredClaimNames.Sub, userId)],
            now,
            now.Add(DefaultLifetime),
            signingCredentials);

        return new UserJwtToken(userId, new JwtSecurityTokenHandler().WriteToken(token));
    }
}
