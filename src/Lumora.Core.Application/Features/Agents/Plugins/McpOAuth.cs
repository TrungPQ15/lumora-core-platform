namespace Lumora.Core.Application.Features.Agents.Plugins;

// Phase 20 (P20-D2): OAuth 2.1 for remote MCP servers, as the MCP authorization specification describes it: protected
// resource metadata names the authorization server, whose metadata gives the endpoints; dynamic client registration
// (RFC 7591) when the server offers it; authorization code with PKCE S256 and the resource indicator (RFC 8707).

/// <summary>The endpoints a server's sign-in uses. Resource is the server address tokens are issued for.</summary>
public sealed record McpOAuthServer(string AuthorizationEndpoint, string TokenEndpoint, string? RegistrationEndpoint, string? Scopes,
    string Resource);

public sealed record McpOAuthClientRegistration(string ClientId, string? ClientSecret);

public sealed record McpOAuthTokens(string AccessToken, string? RefreshToken, DateTime? ExpiresAt);

/// <summary>A sign-in step failed; AuthFailed means the person must sign in again.</summary>
public sealed class McpOAuthException(string message, bool authFailed = false) : Exception(message)
{
    public bool AuthFailed { get; } = authFailed;
}

public interface IMcpOAuthClient
{
    /// <summary>The server's sign-in endpoints, or null when it needs no sign-in or offers none Lumora can use.</summary>
    Task<McpOAuthServer?> DiscoverAsync(string serverUrl, CancellationToken cancellationToken);
    /// <summary>Registers Lumora as a public client (PKCE, no secret unless the server issues one).</summary>
    Task<McpOAuthClientRegistration> RegisterAsync(string registrationEndpoint, string redirectUri, string clientName,
        CancellationToken cancellationToken);
    Task<McpOAuthTokens> ExchangeAsync(string tokenEndpoint, McpOAuthClientRegistration client, string code, string codeVerifier,
        string redirectUri, string resource, CancellationToken cancellationToken);
    Task<McpOAuthTokens> RefreshAsync(string tokenEndpoint, McpOAuthClientRegistration client, string refreshToken, string resource,
        CancellationToken cancellationToken);
}
