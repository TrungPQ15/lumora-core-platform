using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentChatAttachmentRepository
{
    Task AddAsync(AgentChatAttachmentEntity attachment, CancellationToken cancellationToken);
    Task<AgentChatAttachmentEntity?> GetForOwnerAsync(
        Guid id, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentChatAttachmentEntity>> ListForSessionAsync(
        Guid sessionId, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
    // Owners (tenant, user, agent) with attachments waiting for cleanup whose upload window has closed.
    Task<IReadOnlyList<(Guid TenantId, Guid UserId, Guid AgentId)>> ListPendingCleanupOwnersAsync(
        DateTime now, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentChatAttachmentEntity>> ListCleanupAsync(
        Guid tenantId, Guid userId, Guid agentId, DateTime now, CancellationToken cancellationToken);

    // Saves the pending changes. When another writer changed one of the rows meanwhile (row version), nothing is saved,
    // the given attachments are reloaded with their current values (or detached when gone) and false is returned.
    // Tracked: up to limit attachments of the agent that are not deleted (any user), for retention.
    Task<IReadOnlyList<AgentChatAttachmentEntity>> ListLiveForAgentAsync(Guid tenantId, Guid agentId, int limit, CancellationToken cancellationToken);

    Task<bool> TrySaveChangesAsync(IReadOnlyCollection<AgentChatAttachmentEntity> attachments, CancellationToken cancellationToken);
}
