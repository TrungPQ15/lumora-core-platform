using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentChatSessionRepository : IRepository<AgentChatSessionEntity>
{
    Task AddUsageAsync(AiUsageRecordEntity usage, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentChatSessionEntity>> ListForUserAsync(
        Guid tenantId, Guid userId, Guid agentId, DateTime? before, Guid? beforeId,
        int take, CancellationToken cancellationToken);

    Task<bool> ExistsForUserAsync(
        Guid id, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentChatMessageEntity>> ListMessagesForUserAsync(
        Guid sessionId, Guid tenantId, Guid userId, Guid agentId, DateTime? before, Guid? beforeId,
        int take, CancellationToken cancellationToken);

    Task<AgentChatSessionEntity?> GetByIdForTenantUserAndAgentAsync(
        Guid id,
        Guid tenantId,
        Guid userId,
        Guid agentId,
        CancellationToken cancellationToken = default,
        bool includeMessages = true);

    // Tracked, with messages and attachments, including archived sessions.
    // Tracked deleted sessions whose provider conversation (non-empty id) is still to be deleted: never tried (UpdatedAt at deletion)
    // or last tried before retryBefore. Oldest first.
    Task<IReadOnlyList<AgentChatSessionEntity>> ListConversationCleanupAsync(DateTime retryBefore, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentChatSessionEntity>> ListUndeletedForUserAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    // Sessions of an agent started from one origin, newest first (Phase 16 sessions view).
    Task<IReadOnlyList<AgentChatSessionEntity>> ListForAgentAsync(Guid tenantId, Guid agentId, AgentSessionOrigin origin, int limit,
        CancellationToken cancellationToken);

    // One session of the agent with its messages, whoever owns it; callers check access.
    Task<AgentChatSessionEntity?> GetForAgentAsync(Guid tenantId, Guid agentId, Guid sessionId, CancellationToken cancellationToken);
}
