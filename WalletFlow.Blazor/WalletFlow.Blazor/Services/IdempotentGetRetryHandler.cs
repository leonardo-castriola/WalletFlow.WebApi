using System.Net;

namespace WalletFlow.Blazor.Services;

public sealed class IdempotentGetRetryHandler(ILogger<IdempotentGetRetryHandler> logger) : DelegatingHandler
{
    private static readonly TimeSpan[] BackoffDelays =
    [
        TimeSpan.FromMilliseconds(150),
        TimeSpan.FromMilliseconds(400)
    ];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get)
            return await base.SendAsync(request, cancellationToken);

        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await base.SendAsync(request, cancellationToken);
                if (!IsTransientStatus(response.StatusCode) || attempt >= BackoffDelays.Length)
                    return response;

                var statusCode = response.StatusCode;
                response.Dispose();
                logger.LogWarning(
                    "Resposta transitória {StatusCode} em GET {Uri}; nova tentativa {Attempt}/{MaxAttempts}.",
                    (int)statusCode, request.RequestUri?.PathAndQuery, attempt + 1, BackoffDelays.Length);
            }
            catch (HttpRequestException ex) when (attempt < BackoffDelays.Length && !cancellationToken.IsCancellationRequested)
            {
                response?.Dispose();
                logger.LogWarning(
                    ex,
                    "Falha transitória de rede em GET {Uri}; nova tentativa {Attempt}/{MaxAttempts}.",
                    request.RequestUri?.PathAndQuery, attempt + 1, BackoffDelays.Length);
            }

            await Task.Delay(BackoffDelays[attempt], cancellationToken);
        }
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout;
}
