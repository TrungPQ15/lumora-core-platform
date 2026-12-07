using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

/// <summary>
/// A remote MCP server a workspace's agents may use (Phase 18, P18-D1). Administrators manage it; agents choose it in
/// their session setup. The access token is stored protected and never returned. ReadOnlyOnly offers only the tools the
/// server marks read-only; otherwise only AllowedTools are offered (P18-D2).
/// </summary>
public sealed class AgentConnectorEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    // Unique per workspace; how the model names the server ("docs", "tracker").
    public string Label { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? ProtectedToken { get; set; }
    public bool ReadOnlyOnly { get; set; } = true;
    public List<string> AllowedTools { get; set; } = [];
    public bool IsEnabled { get; set; } = true;
    // Phase 19 (P19-D1): which calls wait for the person in direct chat.
    public AgentConnectorApprovalMode ApprovalMode { get; set; } = AgentConnectorApprovalMode.Assisted;

    // Phase 20 (P20-D1): the connector as a plugin. ServerUrl may be empty for a plugin with skills only.
    public string Publisher { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string? IconUrl { get; set; }
    // AgentSkillDefinition[] (Application layer); null when the plugin has none.
    public JsonDocument? Skills { get; set; }

    // Phase 20 (P20-D2): Shared uses ProtectedToken (or nothing); Personal signs each person in with OAuth 2.1.
    public AgentConnectorAuthMode AuthMode { get; set; } = AgentConnectorAuthMode.Shared;
    public string? OAuthClientId { get; set; }
    // Phase 22: the sign-in app from configuration (AgentPlugins:Apps:{name}); when set, OAuthClientId and the secret are unused.
    public string? OAuthAppName { get; set; }
    public string? ProtectedOAuthClientSecret { get; set; }
    public string? OAuthAuthorizationEndpoint { get; set; }
    public string? OAuthTokenEndpoint { get; set; }
    public string? OAuthScopes { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A text file bundled with a plugin's skill (Phase 21): a reference, an agent prompt, a script or a template.</summary>
public sealed class AgentSkillFileEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ConnectorId { get; set; }
    public string SkillName { get; set; } = string.Empty;
    // Relative to the skill's folder, with '/' ("agents/analyzer.md").
    public string Path { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>How a plugin's server is signed in to (Phase 20, P20-D2).</summary>
public enum AgentConnectorAuthMode
{
    // No sign-in, or one token for the whole workspace.
    Shared = 0,
    // Each person signs in with OAuth 2.1; their token is used only in their own chats.
    Personal = 1
}

/// <summary>A person's sign-in to a plugin's server (Phase 20). Tokens are stored protected.</summary>
public sealed class AgentConnectorUserTokenEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid ConnectorId { get; set; }
    public string ProtectedAccessToken { get; set; } = string.Empty;
    public string? ProtectedRefreshToken { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A person's own choice about one plugin of the workspace. IsAdded: they added it to their plugins, so agents that
/// accept personal plugins may use it while it is on. A plugin that is off is used in none of their direct chats, even
/// when an agent has it built in. No row means: not added, and on where an agent brings it.
/// </summary>
public sealed class AgentPersonPluginEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid ConnectorId { get; set; }
    public bool IsAdded { get; set; }
    public bool IsOn { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    // Changes only when the person changes the choice: with a lowered limit, the longest-on plugins stay in use.
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Which connector calls wait for the person's decision (Phase 19, P19-D1).</summary>
public enum AgentConnectorApprovalMode
{
    // Tools the server marks read-only run; any other call waits.
    Assisted = 0,
    // Every call waits, unless the person chose "Always allow" for the tool.
    Ask = 1,
    // No call waits.
    AllowAll = 2
}

/// <summary>A person's "Always allow" for one tool of one connector (Phase 19, P19-D2).</summary>
public sealed class AgentConnectorToolGrantEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid ConnectorId { get; set; }
    public string ToolName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Something an agent remembers about one person across conversations (Phase 18, P18-D4). Private to that person: only
/// they see or delete it, and it is used only in their direct chats with that agent.
/// </summary>
public sealed class AgentMemoryEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid AgentId { get; set; }
    public string Content { get; set; } = string.Empty;
    public Guid? SessionId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
