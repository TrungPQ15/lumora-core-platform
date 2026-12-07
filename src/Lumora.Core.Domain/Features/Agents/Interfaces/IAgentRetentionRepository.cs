using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>Agents whose files the retention worker releases (Phase 9, P9-D6), and each tenant's period (Phase 14).</summary>
public interface IAgentRetentionRepository
{
    // Agents archived longer than their tenant's period (tenants with a period above 0 only) that still hold live chat
    // attachments or knowledge entries; at most limit.
    Task<IReadOnlyList<(Guid TenantId, Guid AgentId)>> ListArchivedWithFilesAsync(DateTime now, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<Guid>> ListLiveKnowledgeFileIdsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    Task<AgentRetentionSettingsEntity?> GetSettingsAsync(Guid tenantId, bool tracking, CancellationToken cancellationToken);

    void AddSettings(AgentRetentionSettingsEntity settings);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
