using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Application.Features.Agents.Services;

namespace Lumora.Core.Infrastructure.Features.Agents.Plugins;

// Discovery, registration and tokens for remote MCP servers (Phase 20). Every address the server's metadata names must be a
// public https URL (AgentConnectorService.IsPublicHttpsUrl), so a hostile server cannot point Lumora at internal hosts.
public sealed class McpOAuthHttpClient(IHttpClientFactory httpClients) : IMcpOAuthClient
{
    // Plugin sign-in and skill downloads: no redirects followed, no cookies, a 20-second timeout (registered in Api).
    public const string HttpClientName = "AgentPlugins";

    private const int MaxBody = 200_000;

    public async Task<McpOAuthServer?> DiscoverAsync(string serverUrl, CancellationToken cancellationToken)
    {
        if (!AgentConnectorService.IsPublicHttpsUrl(serverUrl)) return null;
        var server = new Uri(serverUrl);
        var origin = server.GetLeftPart(UriPartial.Authority);
        var path = server.AbsolutePath.TrimEnd('/');

        // 1. The server says where its protected resource metadata is (WWW-Authenticate on 401), or the well-known address.
        JsonElement? resourceMeta = null;
        var (status, challenge) = await ProbeAsync(serverUrl, cancellationToken);
        if (challenge is not null && Parameter(challenge, "resource_metadata") is { } metaUrl)
            resourceMeta = await GetJsonAsync(metaUrl, cancellationToken);
        resourceMeta ??= await GetJsonAsync($"{origin}/.well-known/oauth-protected-resource{path}", cancellationToken)
            ?? await GetJsonAsync($"{origin}/.well-known/oauth-protected-resource", cancellationToken);
        if (resourceMeta is null && status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) return null;

        // 2. Its authorization server's metadata (RFC 8414, then OpenID discovery), path inserted and appended.
        var authority = resourceMeta is { } meta && meta.TryGetProperty("authorization_servers", out var servers) &&
            servers.ValueKind == JsonValueKind.Array && servers.EnumerateArray().FirstOrDefault().GetString() is { } named
            ? named.TrimEnd('/') : origin;
        if (!AgentConnectorService.IsPublicHttpsUrl(authority)) return null;
        var issuer = new Uri(authority);
        var issuerOrigin = issuer.GetLeftPart(UriPartial.Authority);
        var issuerPath = issuer.AbsolutePath.TrimEnd('/');
        JsonElement? serverMeta = null;
        foreach (var candidate in new[]
        {
            $"{issuerOrigin}/.well-known/oauth-authorization-server{issuerPath}", $"{issuerOrigin}/.well-known/openid-configuration{issuerPath}",
            $"{authority}/.well-known/openid-configuration", $"{issuerOrigin}/.well-known/oauth-authorization-server"
        }.Distinct())
        {
            serverMeta = await GetJsonAsync(candidate, cancellationToken);
            if (serverMeta is not null) break;
        }
        if (serverMeta is not { } metadata || Str(metadata, "authorization_endpoint") is not { } authorize ||
            Str(metadata, "token_endpoint") is not { } token ||
            !AgentConnectorService.IsPublicHttpsUrl(authorize) || !AgentConnectorService.IsPublicHttpsUrl(token))
            return null;
        // PKCE S256 is required by the MCP specification; a server that lists methods must list it.
        if (metadata.TryGetProperty("code_challenge_methods_supported", out var methods) && methods.ValueKind == JsonValueKind.Array &&
            !methods.EnumerateArray().Any(method => method.GetString() == "S256"))
            return null;
        var registration = Str(metadata, "registration_endpoint") is { } register && AgentConnectorService.IsPublicHttpsUrl(register)
            ? register : null;
        var scopes = resourceMeta is { } rm && rm.TryGetProperty("scopes_supported", out var list) && list.ValueKind == JsonValueKind.Array
            ? string.Join(" ", list.EnumerateArray().Select(item => item.GetString()).OfType<string>())
            : null;
        var resource = resourceMeta is { } r && Str(r, "resource") is { } named2 ? named2 : serverUrl;
        return new(authorize, token, registration, string.IsNullOrWhiteSpace(scopes) ? null : scopes, resource);
    }

    public async Task<McpOAuthClientRegistration> RegisterAsync(string registrationEndpoint, string redirectUri, string clientName,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["client_name"] = clientName,
            ["redirect_uris"] = new[] { redirectUri },
            ["grant_types"] = new[] { "authorization_code", "refresh_token" },
            ["response_types"] = new[] { "code" },
            ["token_endpoint_auth_method"] = "none"
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, registrationEndpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        using var json = await SendJsonAsync(request, cancellationToken);
        if (Str(json.RootElement, "client_id") is not { } clientId) throw new McpOAuthException("The server registered no client.");
        return new(clientId, Str(json.RootElement, "client_secret"));
    }

    public Task<McpOAuthTokens> ExchangeAsync(string tokenEndpoint, McpOAuthClientRegistration client, string code, string codeVerifier,
        string redirectUri, string resource, CancellationToken cancellationToken) =>
        TokenAsync(tokenEndpoint, client, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["code_verifier"] = codeVerifier,
            ["resource"] = resource
        }, null, cancellationToken);

    public Task<McpOAuthTokens> RefreshAsync(string tokenEndpoint, McpOAuthClientRegistration client, string refreshToken, string resource,
        CancellationToken cancellationToken) =>
        TokenAsync(tokenEndpoint, client, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["resource"] = resource
        }, refreshToken, cancellationToken);

    private async Task<McpOAuthTokens> TokenAsync(string tokenEndpoint, McpOAuthClientRegistration client, Dictionary<string, string> form,
        string? previousRefreshToken, CancellationToken cancellationToken)
    {
        form["client_id"] = client.ClientId;
        if (!string.IsNullOrEmpty(client.ClientSecret)) form["client_secret"] = client.ClientSecret;
        using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        using var json = await SendJsonAsync(request, cancellationToken, tokenRequest: true);
        var root = json.RootElement;
        if (Str(root, "access_token") is not { } accessToken) throw new McpOAuthException("The server returned no access token.", true);
        DateTime? expires = root.TryGetProperty("expires_in", out var seconds) && seconds.TryGetInt32(out var value)
            ? DateTime.UtcNow.AddSeconds(Math.Max(60, value)) : null;
        return new(accessToken, Str(root, "refresh_token") ?? previousRefreshToken, expires);
    }

    // The unauthenticated MCP initialize request: its status and WWW-Authenticate challenge.
    private async Task<(HttpStatusCode? Status, string? Challenge)> ProbeAsync(string serverUrl, CancellationToken cancellationToken)
    {
        using var client = httpClients.CreateClient(McpOAuthHttpClient.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, serverUrl)
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"Lumora","version":"1"}}}""",
                Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            return (response.StatusCode, response.Headers.WwwAuthenticate.Select(item => item.ToString()).FirstOrDefault());
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    private async Task<JsonElement?> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        if (!AgentConnectorService.IsPublicHttpsUrl(url)) return null;
        using var client = httpClients.CreateClient(McpOAuthHttpClient.HttpClientName);
        try
        {
            using var response = await client.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (text.Length > MaxBody) return null;
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<JsonDocument> SendJsonAsync(HttpRequestMessage request, CancellationToken cancellationToken, bool tokenRequest = false)
    {
        using var client = httpClients.CreateClient(McpOAuthHttpClient.HttpClientName);
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, cancellationToken); }
        catch (HttpRequestException) { throw new McpOAuthException("The server could not be reached."); }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new McpOAuthException("The server did not answer in time."); }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new McpOAuthException($"The server refused the request ({(int)response.StatusCode}).",
                    tokenRequest && (int)response.StatusCode is 400 or 401);
            try { return JsonDocument.Parse(text.Length > MaxBody ? "{}" : text); }
            catch (JsonException) { throw new McpOAuthException("The server answered with something other than JSON."); }
        }
    }

    // resource_metadata="https://…" in a Bearer challenge.
    public static string? Parameter(string challenge, string name)
    {
        var start = challenge.IndexOf(name + "=", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        var value = challenge[(start + name.Length + 1)..].TrimStart();
        if (value.StartsWith('"')) return value[1..].Split('"')[0];
        return value.Split(',')[0].Trim();
    }

    private static string? Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
}
