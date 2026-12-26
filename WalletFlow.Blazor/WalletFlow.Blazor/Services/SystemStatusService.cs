using WalletFlow.Infrastructure.Persistence;

namespace WalletFlow.Blazor.Services;

public sealed record SystemStatusSnapshot(bool Ready, string Status);

public sealed class SystemStatusService(
    IHttpClientFactory httpClientFactory,
    IServiceScopeFactory scopeFactory,
    ILogger<SystemStatusService> logger)
{
    public const string HttpClientName = "SystemStatusApi";
    public static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private SystemStatusSnapshot? _cached;
    private DateTimeOffset _cachedUntilUtc = DateTimeOffset.MinValue;

    public async Task<SystemStatusSnapshot> CheckAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (_cached is not null && now < _cachedUntilUtc)
            return _cached;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            now = DateTimeOffset.UtcNow;
            if (_cached is not null && now < _cachedUntilUtc)
                return _cached;

            var ready = await IsDatabaseReadyAsync(cancellationToken)
                && await IsApiReadyAsync(cancellationToken);
            var snapshot = new SystemStatusSnapshot(ready, ready ? "ready" : "waking");
            _cached = snapshot;
            _cachedUntilUtc = DateTimeOffset.UtcNow.Add(CacheDuration);
            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> IsDatabaseReadyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<WalletDbContext>();
            return await dbContext.Database.CanConnectAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Verificação de prontidão do banco de dados falhou.");
            return false;
        }
    }

    private async Task<bool> IsApiReadyAsync(CancellationToken cancellationToken)
    {
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync("health/ready", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "API ainda não respondeu em /health/ready.");
            return false;
        }
    }
}
