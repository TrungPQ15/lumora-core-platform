using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

// Ratings of answers in direct chat (Phase 17). Counts cover answers in chats that still exist (not deleted).
public sealed record AgentFeedbackCounts(int Helpful, int NotHelpful, int RecentHelpful, int RecentNotHelpful);

// One of the caller's own rated answers, with the question it answered and the run that produced it.
public sealed record AgentRatedAnswer(Guid MessageId, Guid SessionId, Guid? RunId, string Question, string Answer,
    AgentMessageFeedback Rating, DateTime RatedAt);

public interface IAgentFeedbackRepository
{
    // Tracked: an assistant answer in the user's own, not deleted chat with the agent; null otherwise.
    Task<AgentChatMessageEntity?> GetOwnAnswerAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId, Guid messageId,
        CancellationToken cancellationToken);

    // Counts of every person's ratings of the agent's answers; Recent* counts ratings given at or after recentSince.
    Task<AgentFeedbackCounts> CountAsync(Guid tenantId, Guid agentId, DateTime recentSince, CancellationToken cancellationToken);

    // The user's own rated answers, newest rating first; previews are at most previewLength characters.
    Task<IReadOnlyList<AgentRatedAnswer>> ListOwnAsync(Guid tenantId, Guid userId, Guid agentId, AgentMessageFeedback? rating,
        int limit, int previewLength, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
