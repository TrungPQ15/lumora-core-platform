using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentRunRepository
{
    Task AddAsync(AgentRunEntity run, CancellationToken cancellationToken);

    // Read-only; null unless the run belongs to this user's undeleted session of this agent in this tenant.
    // A group member's run with its steps; the caller checks the conversation belongs to the user.
    Task<AgentRunEntity?> GetForGroupAsync(Guid runId, Guid conversationId, Guid tenantId, CancellationToken cancellationToken);

    Task<AgentRunEntity?> GetForOwnerAsync(
        Guid runId, Guid sessionId, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);

    // Read-only runs (with ordered steps) that produced the given assistant messages of one session.
    Task<IReadOnlyList<AgentRunEntity>> ListForAssistantMessagesAsync(
        Guid tenantId, Guid sessionId, IReadOnlyCollection<Guid> assistantMessageIds,
        CancellationToken cancellationToken);

    // Read-only runs (with ordered steps) that produced the given member messages of one group conversation.
    Task<IReadOnlyList<AgentRunEntity>> ListForGroupMessagesAsync(
        Guid tenantId, Guid conversationId, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken);
}
