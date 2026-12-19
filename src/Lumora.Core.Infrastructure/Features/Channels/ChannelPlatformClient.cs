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
            {
                if (response.IsSuccessStatusCode) return new(true);
                var error = await SendErrorAsync(kind, response, cancellationToken);
                logger.LogWarning("Channel send failed. Kind={Kind}, Status={Status}, PlatformCode={PlatformCode}, PlatformSubcode={PlatformSubcode}",
                    kind, (int)response.StatusCode, error.Code, error.Subcode);
                return new(false, error.Summary);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new(false, exception.GetType().Name);
        }
    }

    // ---- Files (2026-12-19). A Telegram file address carries the bot token, like every Bot API path; a Messenger
    // attachment address comes from a signed webhook and is fetched only on Meta's CDN hosts, without the Page token. ----

    public async Task<ChannelDownload> DownloadAsync(ChannelKind kind, string token, ChannelInboundFile file, long maxBytes,
        CancellationToken cancellationToken)
    {
        if (!file.Downloadable) return ChannelDownload.Failed;
        if (file.SizeBytes > maxBytes) return ChannelDownload.TooLarge;
        try
        {
            Uri address;
            if (kind == ChannelKind.Telegram)
            {
                using var response = await http.PostAsJsonAsync(Telegram(token, "getFile"), new { file_id = file.Source }, Json,
                    cancellationToken);
                if (!response.IsSuccessStatusCode) return ChannelDownload.Failed;
                using var document = await ReadAsync(response, cancellationToken);
                if (document?.RootElement.TryGetProperty("result", out var result) != true ||
                    !result.TryGetProperty("file_path", out var pathValue) || pathValue.GetString() is not { Length: > 0 } path ||
                    path.Contains("..", StringComparison.Ordinal))
                    return ChannelDownload.Failed;
                if (result.TryGetProperty("file_size", out var size) && size.TryGetInt64(out var bytes) && bytes > maxBytes)
                    return ChannelDownload.TooLarge;
                address = new Uri($"{Settings.TelegramApiBaseUrl.TrimEnd('/')}/file/bot{token}/{path.TrimStart('/')}");
            }
            else
            {
                if (!Uri.TryCreate(file.Source, UriKind.Absolute, out var source) || !MessengerFileHost(source))
                {
                    logger.LogWarning("Channel file refused: its address is not on Meta's file hosts. Kind={Kind}", kind);
                    return ChannelDownload.Failed;
                }
                address = source;
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var download = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!download.IsSuccessStatusCode)
            {
                logger.LogWarning("Channel file download failed. Kind={Kind}, Status={Status}", kind, (int)download.StatusCode);
                return ChannelDownload.Failed;
            }
            if (download.Content.Headers.ContentLength > maxBytes) return ChannelDownload.TooLarge;
            await using var stream = await download.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > maxBytes) return ChannelDownload.TooLarge;
                buffer.Write(chunk, 0, read);
            }
            return buffer.Length == 0
                ? ChannelDownload.Failed
                : new(buffer.ToArray(), Domain.Enums.ChannelAttachmentStatus.Ready, download.Content.Headers.ContentType?.MediaType);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning("Channel file download failed. Kind={Kind}, ErrorType={ErrorType}", kind, exception.GetType().Name);
            return ChannelDownload.Failed;
        }
    }

    private bool MessengerFileHost(Uri address) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
        Settings.MessengerFileHosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(host => address.Host.Equals(host, StringComparison.OrdinalIgnoreCase) ||
                address.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

    public async Task<ChannelSendResult> SendFileAsync(ChannelKind kind, string token, string externalId, string recipientId,
        ChannelOutboundFile file, CancellationToken cancellationToken)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            var content = new ByteArrayContent(file.Bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
            HttpResponseMessage response;
            if (kind == ChannelKind.Telegram)
            {
                form.Add(new StringContent(recipientId), "chat_id");
                var field = file.IsPhoto ? "photo" : "document";
                form.Add(content, field, file.FileName);
                response = await http.PostAsync(Telegram(token, file.IsPhoto ? "sendPhoto" : "sendDocument"), form, cancellationToken);
            }
            else
            {
                form.Add(new StringContent(JsonSerializer.Serialize(new { id = recipientId }, Json)), "recipient");
                form.Add(new StringContent("RESPONSE"), "messaging_type");
                form.Add(new StringContent(JsonSerializer.Serialize(new
                {
                    attachment = new { type = file.IsPhoto ? "image" : "file", payload = new { is_reusable = false } },
                    metadata = ChannelService.SentByLumora
                }, Json)), "message");
                form.Add(content, "filedata", file.FileName);
                using var request = Graph(HttpMethod.Post, token, $"{externalId}/messages");
                request.Content = form;
                response = await http.SendAsync(request, cancellationToken);
            }
            using (response)
            {
                if (response.IsSuccessStatusCode) return new(true);
                var error = await SendErrorAsync(kind, response, cancellationToken);
                logger.LogWarning("Channel file send failed. Kind={Kind}, Status={Status}, PlatformCode={PlatformCode}, PlatformSubcode={PlatformSubcode}",
                    kind, (int)response.StatusCode, error.Code, error.Subcode);
                return new(false, error.Summary);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new(false, exception.GetType().Name);
        }
    }

    // 2026-12-16: a staff reply on Messenger failed with only "HTTP 400" to go on. Facebook's error code and subcode (and
    // Telegram's error_code) name the reason; they are numbers, so they are logged and kept on the message. The error's
    // message text is not kept: it can quote the customer's or the Page's data.
    private static async Task<(string? Code, string? Subcode, string Summary)> SendErrorAsync(ChannelKind kind,
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null, subcode = null;
        try
        {
            using var body = await ReadAsync(response, cancellationToken);
            if (body?.RootElement is { ValueKind: JsonValueKind.Object } root)
            {
                if (kind == ChannelKind.Telegram)
                    code = Number(root, "error_code");
                else if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                    (code, subcode) = (Number(error, "code"), Number(error, "error_subcode"));
            }
        }
        catch (JsonException)
        {
            // An unreadable body leaves the HTTP status alone.
        }
        var platform = kind == ChannelKind.Telegram ? "Telegram" : "Facebook";
        var summary = $"HTTP {(int)response.StatusCode}" +
            (code is null ? string.Empty : $", {platform} code {code}" + (subcode is null ? string.Empty : $"/{subcode}"));
        return (code, subcode, summary);
    }

    private static string? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;

    // ---- Facebook Login for connect links (2026-12-10). Only the HTTP status and Facebook's error code are logged. ----

    public async Task<string?> ExchangeFacebookCodeAsync(string code, string redirectUri, CancellationToken cancellationToken)
    {
        var appId = Settings.MessengerAppId;
        var appSecret = Settings.MessengerAppSecret;
        if (string.IsNullOrWhiteSpace(appId) || string.IsNullOrWhiteSpace(appSecret)) return null;
        var shortLived = await AccessTokenAsync(new Dictionary<string, string>
        {
            ["client_id"] = appId,
            ["redirect_uri"] = redirectUri,
            ["client_secret"] = appSecret,
            ["code"] = code
        }, "code", cancellationToken);
        if (shortLived is null) return null;
        // A long-lived user token (about 60 days) so the Page tokens read with it do not expire.
        return await AccessTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "fb_exchange_token",
            ["client_id"] = appId,
            ["client_secret"] = appSecret,
            ["fb_exchange_token"] = shortLived
        }, "exchange", cancellationToken);
    }

    public async Task<FacebookPageList?> ListFacebookPagesAsync(string userToken, int max, bool withTokens,
        CancellationToken cancellationToken)
    {
        var pages = new List<FacebookPage>();
        var fields = withTokens ? "id,name,tasks,access_token" : "id,name,tasks";
        string? after = null;
        try
        {
            while (true)
            {
                // The address is built here every time (never Facebook's "next" link), so only the configured host is called.
                var path = $"me/accounts?fields={fields}&limit=100" + (after is null ? string.Empty : $"&after={Uri.EscapeDataString(after)}");
                using var request = Graph(HttpMethod.Get, userToken, path);
                using var response = await http.SendAsync(request, cancellationToken);
                using var body = await ReadAsync(response, cancellationToken);
                if (!response.IsSuccessStatusCode || body is null)
                {
                    LogFacebookError("accounts", response, body);
                    return null;
                }
                var root = body.RootElement;
                if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                    foreach (var item in data.EnumerateArray())
                    {
                        if (pages.Count >= max) return new(pages, true);
                        var id = item.TryGetProperty("id", out var idValue) ? idValue.GetString() : null;
                        if (id is null || !PageId().IsMatch(id)) continue;
                        var name = item.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
                        var tasks = item.TryGetProperty("tasks", out var taskValues) && taskValues.ValueKind == JsonValueKind.Array
                            ? taskValues.EnumerateArray().Select(task => task.GetString()).OfType<string>().ToArray()
                            : Array.Empty<string>();
                        var token = withTokens && item.TryGetProperty("access_token", out var tokenValue) ? tokenValue.GetString() : null;
                        pages.Add(new(id, string.IsNullOrWhiteSpace(name) ? $"Page {id}" : name, tasks, token));
                    }
                var next = root.TryGetProperty("paging", out var paging) &&
                    paging.TryGetProperty("next", out _) &&
                    paging.TryGetProperty("cursors", out var cursors) &&
                    cursors.TryGetProperty("after", out var afterValue)
                        ? afterValue.GetString()
                        : null;
                if (string.IsNullOrEmpty(next) || next == after) return new(pages, false);
                if (pages.Count >= max) return new(pages, true);
                after = next;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning("Facebook accounts failed. ErrorType={ErrorType}", exception.GetType().Name);
            return null;
        }
    }

    private async Task<string?> AccessTokenAsync(Dictionary<string, string> query, string step, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"{Settings.GraphApiBaseUrl.TrimEnd('/')}/{Settings.GraphApiVersion}/oauth/access_token?" +
                string.Join('&', query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
            using var response = await http.GetAsync(new Uri(url), cancellationToken);
            using var body = await ReadAsync(response, cancellationToken);
            if (response.IsSuccessStatusCode && body?.RootElement.TryGetProperty("access_token", out var token) == true &&
                token.GetString() is { Length: > 0 } value)
                return value;
            LogFacebookError(step, response, body);
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning("Facebook token failed. Step={Step}, ErrorType={ErrorType}", step, exception.GetType().Name);
            return null;
        }
    }

    private void LogFacebookError(string step, HttpResponseMessage response, JsonDocument? body)
    {
        var code = body?.RootElement.TryGetProperty("error", out var error) == true && error.TryGetProperty("code", out var value)
            ? value.ToString()
            : null;
        logger.LogWarning("Facebook call failed. Step={Step}, Status={Status}, FacebookCode={FacebookCode}", step,
            (int)response.StatusCode, code);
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
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException) when (!response.IsSuccessStatusCode)
        {
            return null; // An error page that is not JSON.
        }
    }
}
