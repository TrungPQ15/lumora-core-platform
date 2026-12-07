using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Features.Agents.Evaluations;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Microsoft.AspNetCore.DataProtection;

namespace Lumora.Core.Api.Features.Ontology.Services;

/// <summary>Webhook signing secrets at rest, protected with the API's Data Protection keys.</summary>
public sealed class OntologySecretProtector(IDataProtectionProvider provider) : IOntologySecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("Lumora.Ontology.Integrations.Secrets.v1");

    public string Protect(string secret) => _protector.Protect(secret);

    public string? Unprotect(string protectedSecret)
    {
        try
        {
            return _protector.Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>
/// Outbound calls for webhooks and connectors: the "ontology-outbound" client never follows redirects (a redirect
/// could leave the allow-listed host), times out after 15 seconds, and reads at most the requested number of bytes.
/// </summary>
public sealed class OntologyOutboundSender(IHttpClientFactory clients, ILogger<OntologyOutboundSender> logger) : IOntologyOutboundSender
{
    public const string ClientName = "ontology-outbound";

    public async Task<OutboundResponse> SendAsync(OutboundRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(request.Method, request.Uri);
        foreach (var (name, value) in request.Headers)
            if (!message.Headers.TryAddWithoutValidation(name, value))
                return new OutboundResponse(null, null, "InvalidHeader");
        if (request.JsonBody is not null)
            message.Content = new StringContent(request.JsonBody, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        else if (request.FormBody is not null)
            message.Content = new FormUrlEncodedContent(request.FormBody);
        message.Headers.UserAgent.ParseAdd("Lumora-Ontology/1.0");
        try
        {
            using var response = await clients.CreateClient(ClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[Math.Min(request.MaxResponseBytes, 64 * 1024)];
            using var body = new MemoryStream();
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (body.Length + read > request.MaxResponseBytes) return new OutboundResponse((int)response.StatusCode, null, "ResponseTooLarge");
                body.Write(buffer, 0, read);
            }
            return new OutboundResponse((int)response.StatusCode, Encoding.UTF8.GetString(body.ToArray()), null);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Outbound call failed. Host={Host}, ErrorType={ErrorType}", request.Uri.Host, exception.GetType().Name);
            return new OutboundResponse(null, null, exception is TaskCanceledException ? "Timeout" : "Unreachable");
        }
    }
}
