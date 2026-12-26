using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using WalletFlow.Application.Abstractions;

namespace WalletFlow.Infrastructure.Email;

public sealed class BrevoEmailSender(
    IHttpClientFactory httpClientFactory,
    IConfiguration configuration,
    ILogger<BrevoEmailSender> logger) : IEmailSender
{
    public const string HttpClientName = "BrevoEmail";
    public const string DefaultEndpoint = "https://api.brevo.com/v3/smtp/email";

    public Task SendAsync(string recipient, string subject, string htmlBody, CancellationToken cancellationToken = default) =>
        SendAsync(recipient, subject, htmlBody, Array.Empty<EmailAttachment>(), cancellationToken);

    public async Task SendAsync(
        string recipient,
        string subject,
        string htmlBody,
        IReadOnlyCollection<EmailAttachment> attachments,
        CancellationToken cancellationToken = default)
    {
        var apiKey = configuration["Email:Brevo:ApiKey"];
        var senderEmail = configuration["Email:Brevo:From"];
        if (string.IsNullOrWhiteSpace(senderEmail))
            senderEmail = configuration["Email:Smtp:From"];
        var senderName = configuration["Email:Brevo:SenderName"];
        if (string.IsNullOrWhiteSpace(senderName))
            senderName = "WalletFlow";

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(apiKey)) missing.Add("Email:Brevo:ApiKey");
        if (string.IsNullOrWhiteSpace(senderEmail)) missing.Add("Email:Brevo:From");
        if (missing.Count > 0)
            throw new InvalidOperationException($"Configuração Brevo incompleta. Verifique: {string.Join(", ", missing)}.");

        var endpoint = configuration["Email:Brevo:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint))
            endpoint = DefaultEndpoint;

        var payload = new BrevoSendEmailRequest(
            new BrevoSender(senderName.Trim(), senderEmail!.Trim()),
            [new BrevoRecipient(recipient.Trim())],
            subject,
            htmlBody,
            attachments.Count > 0
                ? attachments.Select(a => new BrevoAttachment(a.FileName, Convert.ToBase64String(a.Content))).ToArray()
                : null);

        var client = httpClientFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Add("api-key", apiKey!.Trim());
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await client.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (errorBody.Length > 300)
                errorBody = errorBody[..300];
            logger.LogError(
                "Falha ao enviar e-mail via API Brevo. Status={StatusCode}, Body={ErrorBody}",
                (int)response.StatusCode,
                errorBody);
            throw new InvalidOperationException($"Falha ao enviar e-mail via Brevo (HTTP {(int)response.StatusCode}).");
        }

        logger.LogInformation("A API Brevo aceitou o envio do e-mail.");
    }

    private sealed record BrevoSendEmailRequest(
        [property: JsonPropertyName("sender")] BrevoSender Sender,
        [property: JsonPropertyName("to")] BrevoRecipient[] To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("htmlContent")] string HtmlContent,
        [property: JsonPropertyName("attachment"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        BrevoAttachment[]? Attachment);

    private sealed record BrevoSender(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("email")] string Email);

    private sealed record BrevoRecipient(
        [property: JsonPropertyName("email")] string Email);

    private sealed record BrevoAttachment(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("content")] string Content);
}
