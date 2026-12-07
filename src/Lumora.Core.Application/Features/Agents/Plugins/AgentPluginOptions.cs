namespace Lumora.Core.Application.Features.Agents.Plugins;

/// <summary>
/// <c>AgentPlugins</c> configuration: the public addresses plugin sign-in redirects through. Without them the e-mail base
/// URLs (<c>Email:PublicApiBaseUrl</c>, <c>Email:PublicWebBaseUrl</c>) are used. The redirect URI to register for apps that
/// cannot register themselves is <c>{PublicApiBaseUrl}/api/agent-connectors/oauth/callback</c>.
/// </summary>
public sealed class AgentPluginOptions
{
    public const string SectionName = "AgentPlugins";

    public string? PublicApiBaseUrl { get; set; }
    public string? PublicWebBaseUrl { get; set; }

    /// <summary>
    /// Phase 22: sign-in apps registered beforehand at services that do not let Lumora register itself, by name (for example
    /// <c>AgentPlugins:Apps:google:ClientId</c> and <c>ClientSecret</c>). Secrets come from Key Vault or user secrets, never
    /// from the database or the web app.
    /// </summary>
    public Dictionary<string, AgentPluginAppOptions> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The configured app with this name (any case), or null.</summary>
    public AgentPluginAppOptions? App(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
            : Apps.FirstOrDefault(entry => string.Equals(entry.Key, name.Trim(), StringComparison.OrdinalIgnoreCase)).Value is { IsConfigured: true } app
                ? app : null;

    /// <summary>The names of the configured apps, sorted.</summary>
    public IReadOnlyList<string> AppNames =>
        Apps.Where(entry => entry.Value.IsConfigured).Select(entry => entry.Key.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray();
}

public sealed class AgentPluginAppOptions
{
    public string ClientId { get; set; } = string.Empty;
    public string? ClientSecret { get; set; }
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
}
