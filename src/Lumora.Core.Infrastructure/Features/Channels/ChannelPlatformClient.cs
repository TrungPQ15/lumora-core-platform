using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Features.Channels;
using Lumora.Core.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Infrastructure.Features.Channels;

/// <summary>
/// Telegram's Bot API and Facebook's Graph API (2026-12-07). Only fixed hosts from configuration are called. A Telegram
/// token is part of the request path, so the named client has its request logging removed at registration; Graph calls
/// carry the Page token in the Authorization header. Errors are returned as short codes, never with the app's response.
/// </summary>
public sealed partial class ChannelPlatformClient(
    HttpClient http, IOptions<ChannelOptions> options, ILogger<ChannelPlatformClient> logger) : IChannelPlatformClient
{
    public const string HttpClientName = "lumora-channels";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"^\d{3,20}:[A-Za-z0-9_-]{20,100}$")]
    public static partial Regex TelegramToken();
    [GeneratedRegex(@"^\d{5,30}$")]
    public static partial Regex PageId();

    private ChannelOptions Settings => options.Value;

    public async Task<ChannelAccount?> IdentifyAsync(ChannelKind kind, string token, string? pageId, CancellationToken cancellationToken)
    {
        try
        {
            if (kind == ChannelKind.Telegram)
            {
                if (!TelegramToken().IsMatch(token)) return null;
                using var response = await http.GetAsync(Telegram(token, "getMe"), cancellationToken);
                if (!response.IsSuccessStatusCode) return null;
                using var document = await ReadAsync(response, cancellationToken);
                if (document?.RootElement.TryGetProperty("result", out var bot) != true) return null;
                var id = bot.TryGetProperty("id", out var idValue) ? idValue.ToString() : null;
                var username = bot.TryGetProperty("username", out var name) ? name.GetString() : null;
                return id is null ? null : new(id, username is null ? $"Telegram {id}" : $"@{username}");
            }
            if (pageId is null || !PageId().IsMatch(pageId)) return null;
            using var request = Graph(HttpMethod.Get, token, $"{pageId}?fields=id,name");
            using var page = await http.SendAsync(request, cancellationToken);
            if (!page.IsSuccessStatusCode) return null;
            using var body = await ReadAsync(page, cancellationToken);
            if (body is null || !body.RootElement.TryGetProperty("id", out var pageIdValue) ||
                pageIdValue.GetString() != pageId) return null;
            var pageName = body.RootElement.TryGetProperty("name", out var pageNameValue) ? pageNameValue.GetString() : null;
            return new(pageId, pageName ?? $"Page {pageId}");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning("Channel identify failed. Kind={Kind}, ErrorType={ErrorType}", kind, exception.GetType().Name);
            return null;
        }
    }

    public async Task<string?> RegisterAsync(ChannelKind kind, string token, string externalId, string webhookUrl, string secret,
        CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response;
            if (kind == ChannelKind.Telegram)
            {
                response = await http.PostAsJsonAsync(Telegram(token, "setWebhook"), new
                {
                    url = webhookUrl,
                    secret_token = secret,
                    allowed_updates = new[] { "message" },
                    drop_pending_updates = true
                }, Json, cancellationToken);
            }
            else
            {
                using var request = Graph(HttpMethod.Post, token, $"{externalId}/subscribed_apps?subscribed_fields=messages,messaging_postbacks,message_echoes");
                response = await http.SendAsync(request, cancellationToken);
            }
            using (response)
                return response.IsSuccessStatusCode ? null : $"HTTP {(int)response.StatusCode}";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return exception.GetType().Name;
        }
    }

    public async Task UnregisterAsync(ChannelKind kind, string token, string externalId, CancellationToken cancellationToken)
    {
        try
        {
            if (kind == ChannelKind.Telegram)
            {
                using var _ = await http.PostAsJsonAsync(Telegram(token, "deleteWebhook"), new { drop_pending_updates = true }, Json,
                    cancellationToken);
            }
            else
            {
                using var request = Graph(HttpMethod.Delete, token, $"{externalId}/subscribed_apps");
                using var _ = await http.SendAsync(request, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            logger.LogInformation("Channel unregister failed. Kind={Kind}, ErrorType={ErrorType}", kind, exception.GetType().Name);
        }
    }

    public async Task<ChannelSendResult> SendTextAsync(ChannelKind kind, string token, string externalId, string recipientId,
        string text, CancellationToken cancellationToken)
    {
        try
        {
            HttpResponseMessage response;
            if (kind == ChannelKind.Telegram)
            {
                response = await http.PostAsJsonAsync(Telegram(token, "sendMessage"), new { chat_id = recipientId, text }, Json,
                    cancellationToken);
            }
            else
            {
                using var request = Graph(HttpMethod.Post, token, $"{externalId}/messages");
                request.Content = JsonContent.Create(new
                {
                    recipient = new { id = recipientId },
                    messaging_type = "RESPONSE",
                    // Returned in the echo, so Lumora tells its own messages from replies sent in the Page's inbox.
                    message = new { text, metadata = ChannelService.SentByLumora }
                }, options: Json);
                response = await http.SendAsync(request, cancellationToken);
            }
            using (response)
                return response.IsSuccessStatusCode ? new(true) : new(false, $"HTTP {(int)response.StatusCode}");
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new(false, exception.GetType().Name);
        }
    }

    private Uri Telegram(string token, string method) =>
        new($"{Settings.TelegramApiBaseUrl.TrimEnd('/')}/bot{token}/{method}");

    private HttpRequestMessage Graph(HttpMethod method, string token, string path)
    {
        var request = new HttpRequestMessage(method,
            new Uri($"{Settings.GraphApiBaseUrl.TrimEnd('/')}/{Settings.GraphApiVersion}/{path}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task<JsonDocument?> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }
}
