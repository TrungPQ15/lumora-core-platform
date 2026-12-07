using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentFeedbackRepository(CoreDbContext context) : IAgentFeedbackRepository
{
    public Task<AgentChatMessageEntity?> GetOwnAnswerAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId, Guid messageId,
        CancellationToken cancellationToken) =>
        // Tracked: the API's context does not track by default, and the rating is saved through this entity.
        context.AgentChatMessage.AsTracking()
            .Where(message => message.Id == messageId && message.TenantId == tenantId && message.SessionId == sessionId &&
                message.Role == AgentChatMessageRole.Assistant && message.DeletedAt == null &&
                message.Session.UserId == userId && message.Session.AgentId == agentId && message.Session.DeletedAt == null)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<AgentFeedbackCounts> CountAsync(Guid tenantId, Guid agentId, DateTime recentSince, CancellationToken cancellationToken)
    {
        var rows = await Rated(tenantId, agentId)
            .GroupBy(message => new { message.Feedback, Recent = message.FeedbackAt >= recentSince })
            .Select(group => new { group.Key.Feedback, group.Key.Recent, Count = group.Count() })
            .ToListAsync(cancellationToken);
        int Sum(AgentMessageFeedback rating, bool recentOnly) =>
            rows.Where(row => row.Feedback == rating && (!recentOnly || row.Recent)).Sum(row => row.Count);
        return new(Sum(AgentMessageFeedback.Helpful, false), Sum(AgentMessageFeedback.NotHelpful, false),
            Sum(AgentMessageFeedback.Helpful, true), Sum(AgentMessageFeedback.NotHelpful, true));
    }

    public async Task<IReadOnlyList<AgentRatedAnswer>> ListOwnAsync(Guid tenantId, Guid userId, Guid agentId,
        AgentMessageFeedback? rating, int limit, int previewLength, CancellationToken cancellationToken)
    {
        var rows = await Rated(tenantId, agentId)
            .Where(message => message.Session.UserId == userId && (rating == null || message.Feedback == rating))
            .OrderByDescending(message => message.FeedbackAt).ThenByDescending(message => message.Id)
            .Take(limit)
            .Select(message => new
            {
                message.Id,
                message.SessionId,
                message.Content,
                Rating = message.Feedback!.Value,
                RatedAt = message.FeedbackAt!.Value,
                RunId = context.AgentRun
                    .Where(run => run.TenantId == tenantId && run.AssistantMessageId == message.Id)
                    .Select(run => (Guid?)run.Id).FirstOrDefault(),
                // The question is the person's latest message before the answer.
                Question = context.AgentChatMessage
                    .Where(question => question.TenantId == tenantId && question.SessionId == message.SessionId &&
                        question.Role == AgentChatMessageRole.User && question.DeletedAt == null && question.Sequence < message.Sequence)
                    .OrderByDescending(question => question.Sequence)
                    .Select(question => question.Content).FirstOrDefault()
            })
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        return rows.Select(row => new AgentRatedAnswer(row.Id, row.SessionId, row.RunId, Preview(row.Question ?? "", previewLength),
            Preview(row.Content, previewLength), row.Rating, row.RatedAt)).ToArray();
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);

    private IQueryable<AgentChatMessageEntity> Rated(Guid tenantId, Guid agentId) =>
        context.AgentChatMessage.AsNoTracking()
            .Where(message => message.TenantId == tenantId && message.Feedback != null && message.DeletedAt == null &&
                message.Session.AgentId == agentId && message.Session.DeletedAt == null);

    private static string Preview(string text, int length) =>
        text.Length <= length ? text : string.Concat(text.AsSpan(0, length - 1), "…");
}
