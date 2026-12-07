namespace Lumora.Core.Application.Features.Agents.Contracts;

// The token is write-only: responses say only whether one is set.
public sealed record AgentConnectorResponse(
    Guid Id,
    string Name,
    string Label,
    string ServerUrl,
    string Description,
    bool HasToken,
    bool ReadOnlyOnly,
    IReadOnlyList<string> AllowedTools,
    bool IsEnabled,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    Lumora.Core.Domain.Entities.AgentConnectorApprovalMode ApprovalMode = Lumora.Core.Domain.Entities.AgentConnectorApprovalMode.Assisted,
    // Phase 20: the plugin's catalog details, sign-in and skills. The client secret is write-only.
    string Publisher = "",
    string Category = "",
    string? IconUrl = null,
    Lumora.Core.Domain.Entities.AgentConnectorAuthMode AuthMode = Lumora.Core.Domain.Entities.AgentConnectorAuthMode.Shared,
    string? OAuthClientId = null,
    bool HasOAuthClientSecret = false,
    IReadOnlyList<Sessions.AgentSkillDefinition>? Skills = null,
    // The scopes asked for at sign-in (space-separated); null asks for every scope the server lists.
    string? OAuthScopes = null,
    // Phase 22: the configured sign-in app this plugin uses, or null when Lumora registered itself.
    string? OAuthAppName = null);

// Token: null keeps the stored token, "" removes it, any other value replaces it (create: null or "" means none).
public sealed record SaveAgentConnectorRequest(
    string? Name,
    string? Label,
    string? ServerUrl,
    string? Description,
    string? Token,
    bool ReadOnlyOnly,
    IReadOnlyList<string>? AllowedTools,
    bool IsEnabled = true,
    Lumora.Core.Domain.Entities.AgentConnectorApprovalMode ApprovalMode = Lumora.Core.Domain.Entities.AgentConnectorApprovalMode.Assisted,
    // Phase 20 details. Sign-in clients are never typed here (Phase 22): Lumora registers itself when the server allows it,
    // otherwise OAuthAppName names an app from configuration (AgentPlugins:Apps:{name}).
    string? Publisher = null,
    string? Category = null,
    string? IconUrl = null,
    Lumora.Core.Domain.Entities.AgentConnectorAuthMode AuthMode = Lumora.Core.Domain.Entities.AgentConnectorAuthMode.Shared,
    IReadOnlyList<Sessions.AgentSkillDefinition>? Skills = null,
    // "Each person" only: the scopes to ask for (space-separated); empty asks for every scope the server lists.
    string? OAuthScopes = null,
    string? OAuthAppName = null);

// Phase 20: a plugin the catalog offers (a known public MCP server); administrators add it as a connector.
// NeedsRegisteredApp: the service does not let Lumora register itself, so AppName names the configured app it uses.
public sealed record AgentPluginCatalogEntry(string Key, string Name, string Publisher, string Category, string ServerUrl,
    string Description, Lumora.Core.Domain.Entities.AgentConnectorAuthMode AuthMode, bool NeedsRegisteredApp, string? Scopes = null,
    string? AppName = null, string? IconUrl = null);

// The catalog, the redirect address to register for apps, and the names of the sign-in apps configured on this server.
public sealed record AgentPluginCatalogResponse(IReadOnlyList<AgentPluginCatalogEntry> Entries, string? RedirectUri,
    IReadOnlyList<string>? Apps = null);

// Phase 22: the catalog as platform administrators keep it. AppConfigured: the named app has a client ID in configuration.
public sealed record AgentPluginCatalogItemResponse(Guid Id, string Key, string Name, string Publisher, string Category, string ServerUrl,
    string Description, Lumora.Core.Domain.Entities.AgentConnectorAuthMode AuthMode, string? Scopes, string? AppName, bool AppConfigured,
    string? IconUrl, bool IsEnabled, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record AgentPluginCatalogAdminResponse(IReadOnlyList<AgentPluginCatalogItemResponse> Items, string? RedirectUri,
    IReadOnlyList<string> Apps);

public sealed record SaveAgentPluginCatalogEntryRequest(string? Key, string? Name, string? Publisher, string? Category, string? ServerUrl,
    string? Description, Lumora.Core.Domain.Entities.AgentConnectorAuthMode AuthMode, string? Scopes = null, string? AppName = null,
    string? IconUrl = null, bool IsEnabled = true);

// Phase 20: a plugin the person signs in to, and whether they have.
public sealed record AgentPluginConnectionResponse(Guid ConnectorId, string Name, string Publisher, string? IconUrl, bool Connected,
    DateTime? ConnectedAt);

public sealed record ConnectAgentPluginRequest(string? ReturnPath);

/// <summary>
/// One plugin the workspace supports, as a person sees it under Settings › Plugins. Added: it is in their own list.
/// On: their agents may use it. UsedByAgents: the agents they can chat with that have it built in. Addable: adding it
/// would give some agent something it does not already have.
/// </summary>
public sealed record AgentPersonalPluginResponse(Guid ConnectorId, string Name, string Publisher, string? IconUrl,
    string Description, bool NeedsSignIn, bool Connected, bool Added, bool On, IReadOnlyList<string> UsedByAgents,
    bool Addable);

// Limit: how many added plugins may be on (0: the workspace turned personal plugins off). OnCount: how many are.
// AcceptingAgents: the agents the person can chat with that take their own plugins; with none, added plugins do not run.
public sealed record AgentPersonalPluginsResponse(int Limit, int OnCount, IReadOnlyList<AgentPersonalPluginResponse> Items,
    IReadOnlyList<string> AcceptingAgents);

public sealed record SetAgentPersonalPluginRequest(bool On);

/// <summary>
/// 2026-11-27: one plugin of an agent as the chat's "@" picker shows it to the caller. Ready: the person can use it now
/// (it needs no sign-in, or they signed in). NeedsSignIn: it asks each person to sign in (Settings › Account › Your
/// plugins).
/// </summary>
public sealed record AgentChatPluginResponse(Guid ConnectorId, string Name, string Publisher, string? IconUrl, string Description,
    bool NeedsSignIn, bool Ready,
    // Personal: from the person's own plugins, not built into the agent. Off: the person turned it off. Blocked: the
    // person's own plugin, on, but this agent does not take own plugins.
    bool Personal = false, bool Off = false, bool Blocked = false);

// Where to send the person to sign in to the plugin's service.
public sealed record ConnectAgentPluginResponse(string AuthorizationUrl);

// Phase 21: skills found in a GitHub folder or an archive. Exists: a plugin with this label already holds the skill (importing
// replaces it). Error: why it cannot be imported.
public sealed record SkillPreviewItem(string Name, string Description, string? License, int FileCount, IReadOnlyList<string> Skipped,
    string? Error, bool Exists);

public sealed record SkillPreviewResponse(string Publisher, IReadOnlyList<SkillPreviewItem> Skills);

// Names: the skills to import (null imports every valid one).
public sealed record ImportSkillsRequest(string? GitHubUrl, IReadOnlyList<string>? Names);

// A person's "Always allow" for one tool of one connector (Phase 19).
public sealed record AgentToolGrantResponse(Guid Id, Guid ConnectorId, string ConnectorName, string ToolName, DateTime CreatedAt);

public sealed record AgentMemoryResponse(Guid Id, string Content, Guid? SessionId, DateTime CreatedAt);
