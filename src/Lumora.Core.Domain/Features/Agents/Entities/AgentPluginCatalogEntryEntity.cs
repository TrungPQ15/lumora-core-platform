namespace Lumora.Core.Domain.Entities;

/// <summary>
/// Phase 22: a plugin the platform offers every workspace (platform-wide, no tenant). Platform administrators keep the list;
/// workspace administrators add an entry as one of their plugins and may change their copy. AppName names the sign-in app
/// from configuration (AgentPlugins:Apps:{name}) for services that do not let Lumora register itself.
/// </summary>
public sealed class AgentPluginCatalogEntryEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string ServerUrl { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public AgentConnectorAuthMode AuthMode { get; set; } = AgentConnectorAuthMode.Shared;
    // Space-separated scopes asked for at sign-in; null asks for every scope the server lists.
    public string? Scopes { get; set; }
    public string? AppName { get; set; }
    public string? IconUrl { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
