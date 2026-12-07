namespace Lumora.Core.Domain.Entities;

/// <summary>
/// A tenant's agent settings. The row also marks that the tenant's default categories were created, so a tenant
/// that deletes every category keeps an empty list. <see cref="AllowedFunctionApiNames"/> null allows every
/// function tool; a list (even empty) allows only those.
/// </summary>
public sealed class TenantAgentPolicyEntity
{
    public Guid TenantId { get; set; }
    public List<string>? AllowedFunctionApiNames { get; set; }
    /// <summary>How many personal plugins each person may have on; 0 turns personal plugins off.</summary>
    public int PersonalPluginLimit { get; set; } = Constants.AgentConnectorLimits.DefaultPersonalOn;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}
