using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Ontology.Integrations;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Agents.Plugins;

public interface IAgentPluginSignIn
{
    /// <summary>The workspace's "Each person" plugins and whether the person signed in to each.</summary>
    Task<IReadOnlyList<AgentPluginConnectionResponse>> ListMineAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid>? onlyIds,
        CancellationToken cancellationToken);
    Task<Result<string>> StartAsync(Guid tenantId, Guid userId, Guid connectorId, string? returnPath, CancellationToken cancellationToken);

    // 2026-11-27: these plugins (an agent's) as the person sees them in the chat's "@" picker, in the given order.
    Task<IReadOnlyList<AgentChatPluginResponse>> ListForChatAsync(Guid tenantId, Guid userId, IReadOnlyList<Guid> connectorIds,
        CancellationToken cancellationToken);
    /// <summary>Finishes the server's redirect and returns where the browser goes next.</summary>
    Task<string> CompleteAsync(string? code, string? state, string? error, CancellationToken cancellationToken);
    Task<Result<bool>> DisconnectAsync(Guid tenantId, Guid userId, Guid connectorId, CancellationToken cancellationToken);
    /// <summary>The person's access token for the plugin, refreshed when it is about to expire; null when not signed in.</summary>
    Task<string?> AccessTokenAsync(Guid tenantId, Guid userId, AgentConnectorEntity connector, CancellationToken cancellationToken);
    /// <summary>Where servers send the browser back; null until the API's public address is configured.</summary>
    string? RedirectUri { get; }
    /// <summary>Phase 22: the sign-in apps configured on this server (AgentPlugins:Apps), by name.</summary>
    IReadOnlyList<string> AppNames { get; }
    bool HasApp(string name);
}

public static class AgentPluginErrors
{
    public static readonly AppError NotFound = new("AGENT_PLUGIN_NOT_FOUND", "The plugin was not found.", ErrorType.NotFound);
    public static readonly AppError NotPersonal = new("AGENT_PLUGIN_NOT_PERSONAL",
        "This plugin does not ask each person to sign in.", ErrorType.Validation);
    public static readonly AppError NotReady = new("AGENT_PLUGIN_NOT_READY",
        "This plugin's sign-in is not set up yet; ask your administrator.", ErrorType.Validation);
}

// Phase 20 (P20-D2, D3): each person signs in to a plugin's server with OAuth 2.1 and PKCE. The state is encrypted and holds
// the workspace, person, plugin, verifier, return path and a ten-minute expiry. Tokens are stored protected and refreshed a
// minute before they expire; a refused refresh removes the sign-in so the chat offers Connect again.
public sealed class AgentPluginSignInService(
    IAgentConnectorRepository connectors,
    IMcpOAuthClient oauth,
    IOntologySecretProtector secrets,
    IOptions<AgentPluginOptions> options,
    ILogger<AgentPluginSignInService> logger) : IAgentPluginSignIn
{
    private static readonly TimeSpan StateLifetime = TimeSpan.FromMinutes(10);
    private const string DefaultReturnPath = "/settings?section=plugins";

    public IReadOnlyList<string> AppNames => options.Value.AppNames;

    public bool HasApp(string name) => options.Value.App(name) is not null;

    public string? RedirectUri =>
        Uri.TryCreate(options.Value.PublicApiBaseUrl?.TrimEnd('/'), UriKind.Absolute, out var api)
            ? $"{api.AbsoluteUri.TrimEnd('/')}/api/agent-connectors/oauth/callback"
            : null;

    public async Task<IReadOnlyList<AgentPluginConnectionResponse>> ListMineAsync(Guid tenantId, Guid userId, IReadOnlyCollection<Guid>? onlyIds,
        CancellationToken cancellationToken)
    {
        var tokens = await connectors.ListUserTokensAsync(tenantId, userId, cancellationToken);
        return (await connectors.ListAsync(tenantId, cancellationToken))
            .Where(item => item.IsEnabled && item.AuthMode == AgentConnectorAuthMode.Personal && (onlyIds is null || onlyIds.Contains(item.Id)))
            .Select(item =>
            {
                var token = tokens.FirstOrDefault(entry => entry.ConnectorId == item.Id);
                return new AgentPluginConnectionResponse(item.Id, item.Name, item.Publisher, item.IconUrl, token is not null, token?.CreatedAt);
            }).ToArray();
    }

    public async Task<IReadOnlyList<AgentChatPluginResponse>> ListForChatAsync(Guid tenantId, Guid userId, IReadOnlyList<Guid> connectorIds,
        CancellationToken cancellationToken)
    {
        if (connectorIds.Count == 0) return [];
        var tokens = await connectors.ListUserTokensAsync(tenantId, userId, cancellationToken);
        var enabled = (await connectors.ListAsync(tenantId, cancellationToken)).Where(item => item.IsEnabled).ToDictionary(item => item.Id);
        return connectorIds.Where(enabled.ContainsKey).Select(id =>
        {
            var item = enabled[id];
            var personal = item.AuthMode == AgentConnectorAuthMode.Personal;
            return new AgentChatPluginResponse(item.Id, item.Name, item.Publisher, item.IconUrl, item.Description, personal,
                !personal || tokens.Any(token => token.ConnectorId == item.Id));
        }).ToArray();
    }

    public async Task<Result<string>> StartAsync(Guid tenantId, Guid userId, Guid connectorId, string? returnPath,
        CancellationToken cancellationToken)
    {
        var connector = (await connectors.ListAsync(tenantId, cancellationToken)).FirstOrDefault(item => item.Id == connectorId && item.IsEnabled);
        if (connector is null) return Result<string>.Failure(AgentPluginErrors.NotFound);
        if (connector.AuthMode != AgentConnectorAuthMode.Personal) return Result<string>.Failure(AgentPluginErrors.NotPersonal);
        if (ClientFor(connector) is not { } client || connector.OAuthAuthorizationEndpoint is not { } authorize ||
            RedirectUri is not { } redirectUri)
            return Result<string>.Failure(AgentPluginErrors.NotReady);
        var clientId = client.ClientId;
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = secrets.Protect(JsonSerializer.Serialize(new SignInState(tenantId, userId, connectorId, verifier,
            SafeReturnPath(returnPath), DateTimeOffset.UtcNow.Add(StateLifetime).ToUnixTimeSeconds())));
        var query = new List<(string, string?)>
        {
            ("response_type", "code"), ("client_id", clientId), ("redirect_uri", redirectUri), ("state", state),
            ("code_challenge", challenge), ("code_challenge_method", "S256"), ("resource", connector.ServerUrl),
            ("scope", string.IsNullOrWhiteSpace(connector.OAuthScopes) ? null : connector.OAuthScopes)
        };
        // Google issues a refresh token only for offline access, and again only when the person consents again.
        if (Uri.TryCreate(authorize, UriKind.Absolute, out var authorizeUri) && authorizeUri.Host == "accounts.google.com")
            query.AddRange([("access_type", "offline"), ("prompt", "consent")]);
        var separator = authorize.Contains('?') ? '&' : '?';
        return Result<string>.Success(authorize + separator + string.Join("&", query.Where(item => item.Item2 is not null)
            .Select(item => $"{item.Item1}={Uri.EscapeDataString(item.Item2!)}")));
    }

    public async Task<string> CompleteAsync(string? code, string? state, string? error, CancellationToken cancellationToken)
    {
        var flow = ReadState(state);
        var back = flow?.ReturnPath ?? DefaultReturnPath;
        if (flow is null || DateTimeOffset.UtcNow.ToUnixTimeSeconds() > flow.ExpiresAt) return WebUrl(back, null, "failed");
        if (!string.IsNullOrEmpty(error) || string.IsNullOrWhiteSpace(code)) return WebUrl(back, flow.ConnectorId, error == "access_denied" ? "cancelled" : "failed");
        var connector = (await connectors.ListAsync(flow.TenantId, cancellationToken)).FirstOrDefault(item => item.Id == flow.ConnectorId);
        if (connector is not { AuthMode: AgentConnectorAuthMode.Personal, OAuthTokenEndpoint: { } tokenEndpoint } ||
            ClientFor(connector) is not { } client || RedirectUri is not { } redirectUri)
            return WebUrl(back, flow.ConnectorId, "failed");
        try
        {
            var tokens = await oauth.ExchangeAsync(tokenEndpoint, client, code, flow.Verifier, redirectUri, connector.ServerUrl,
                cancellationToken);
            var stored = await connectors.GetUserTokenAsync(flow.UserId, connector.Id, cancellationToken);
            if (stored is null)
            {
                stored = new AgentConnectorUserTokenEntity { TenantId = flow.TenantId, UserId = flow.UserId, ConnectorId = connector.Id };
                await connectors.AddUserTokenAsync(stored, cancellationToken);
            }
            Store(stored, tokens);
            await connectors.SaveChangesAsync(cancellationToken);
            return WebUrl(back, connector.Id, "connected");
        }
        catch (McpOAuthException exception)
        {
            logger.LogWarning("Signing in to plugin {ConnectorId} failed. AuthFailed={AuthFailed}", connector.Id, exception.AuthFailed);
            return WebUrl(back, connector.Id, "failed");
        }
    }

    public async Task<Result<bool>> DisconnectAsync(Guid tenantId, Guid userId, Guid connectorId, CancellationToken cancellationToken)
    {
        if (await connectors.GetUserTokenAsync(userId, connectorId, cancellationToken) is not { } token || token.TenantId != tenantId)
            return Result<bool>.Failure(AgentPluginErrors.NotFound);
        connectors.RemoveUserToken(token);
        await connectors.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<string?> AccessTokenAsync(Guid tenantId, Guid userId, AgentConnectorEntity connector, CancellationToken cancellationToken)
    {
        if (await connectors.GetUserTokenAsync(userId, connector.Id, cancellationToken) is not { } stored || stored.TenantId != tenantId) return null;
        if (stored.ExpiresAt is null || stored.ExpiresAt > DateTime.UtcNow.AddMinutes(1))
            return secrets.Unprotect(stored.ProtectedAccessToken);
        if (stored.ProtectedRefreshToken is not { } protectedRefresh || secrets.Unprotect(protectedRefresh) is not { } refreshToken ||
            ClientFor(connector) is not { } client || connector.OAuthTokenEndpoint is not { } tokenEndpoint)
            return null;
        try
        {
            Store(stored, await oauth.RefreshAsync(tokenEndpoint, client, refreshToken, connector.ServerUrl, cancellationToken));
            await connectors.SaveChangesAsync(cancellationToken);
            return secrets.Unprotect(stored.ProtectedAccessToken);
        }
        catch (McpOAuthException exception)
        {
            logger.LogWarning("Refreshing the sign-in to plugin {ConnectorId} failed. AuthFailed={AuthFailed}", connector.Id, exception.AuthFailed);
            if (exception.AuthFailed)
            {
                connectors.RemoveUserToken(stored);
                await connectors.SaveChangesAsync(cancellationToken);
            }
            return null;
        }
    }

    // Phase 22: a configured app (AgentPlugins:Apps) when the plugin names one, otherwise the client Lumora registered.
    private McpOAuthClientRegistration? ClientFor(AgentConnectorEntity connector)
    {
        if (connector.OAuthAppName is { Length: > 0 } appName)
            return options.Value.App(appName) is { } app
                ? new(app.ClientId.Trim(), string.IsNullOrWhiteSpace(app.ClientSecret) ? null : app.ClientSecret.Trim())
                : null;
        return connector.OAuthClientId is { Length: > 0 } clientId
            ? new(clientId, connector.ProtectedOAuthClientSecret is { } secret ? secrets.Unprotect(secret) : null)
            : null;
    }

    private void Store(AgentConnectorUserTokenEntity stored, McpOAuthTokens tokens)
    {
        stored.ProtectedAccessToken = secrets.Protect(tokens.AccessToken);
        if (!string.IsNullOrEmpty(tokens.RefreshToken)) stored.ProtectedRefreshToken = secrets.Protect(tokens.RefreshToken);
        stored.ExpiresAt = tokens.ExpiresAt;
        stored.UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>A relative path inside the web app to return to, or the account settings.</summary>
    public static string SafeReturnPath(string? value) =>
        value is { Length: > 1 and <= 500 } path && path[0] == '/' && path[1] != '/' && !path.Contains('\\') && !path.Contains("://")
            ? path
            : DefaultReturnPath;

    private string WebUrl(string returnPath, Guid? connectorId, string outcome)
    {
        var separator = returnPath.Contains('?') ? '&' : '?';
        var path = $"{returnPath}{separator}plugin={Uri.EscapeDataString(outcome)}" + (connectorId is Guid id ? $"&pluginId={id}" : "");
        return Uri.TryCreate(options.Value.PublicWebBaseUrl?.TrimEnd('/'), UriKind.Absolute, out var web)
            ? $"{web.AbsoluteUri.TrimEnd('/')}{path}"
            : path;
    }

    private SignInState? ReadState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Length > 4000 || secrets.Unprotect(state) is not { } json) return null;
        try { return JsonSerializer.Deserialize<SignInState>(json); }
        catch (JsonException) { return null; }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record SignInState(Guid TenantId, Guid UserId, Guid ConnectorId, string Verifier, string ReturnPath, long ExpiresAt);
}
