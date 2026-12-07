namespace Lumora.Core.Domain.Entities;

// Phase 14: how long a tenant keeps the files of archived agents (chat attachments and knowledge). Set by an administrator
// in Settings; no row or 0 days means files stay while the agent is archived.
public class AgentRetentionSettingsEntity
{
    public Guid TenantId { get; set; }
    public int ArchivedAgentFileDays { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}
