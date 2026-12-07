using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentRunRepository(CoreDbContext db) : IAgentRunRepository
{
    public async Task AddAsync(AgentRunEntity run, CancellationToken cancellationToken) =>
        await db.AgentRun.AddAsync(run, cancellationToken);

    // The session query filter hides deleted sessions, so a deleted thread exposes no runs.
    public Task<AgentRunEntity?> GetForOwnerAsync(
        Guid runId, Guid sessionId, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken) =>
        db.AgentRun
            .Include(run => run.Steps.OrderBy(step => step.Sequence))
            .Where(run => run.Id == runId && run.SessionId == sessionId && run.TenantId == tenantId &&
                run.UserId == userId && run.AgentId == agentId &&
                db.AgentChatSession.Any(session => session.Id == sessionId && session.TenantId == tenantId &&
                    session.UserId == userId && session.AgentId == agentId))
            .AsSplitQuery()
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentRunEntity>> ListForAssistantMessagesAsync(
        Guid tenantId, Guid sessionId, IReadOnlyCollection<Guid> assistantMessageIds,
        CancellationToken cancellationToken)
    {
        if (assistantMessageIds.Count == 0) return [];
        return await db.AgentRun
            .Include(run => run.Steps.OrderBy(step => step.Sequence))
            .Where(run => run.TenantId == tenantId && run.SessionId == sessionId &&
                run.AssistantMessageId != null && assistantMessageIds.Contains(run.AssistantMessageId.Value))
            .AsSplitQuery()
            .ToArrayAsync(cancellationToken);
    }

    public Task<AgentRunEntity?> GetForGroupAsync(Guid runId, Guid conversationId, Guid tenantId, CancellationToken cancellationToken) =>
        db.AgentRun.AsNoTracking().Include(run => run.Steps.OrderBy(step => step.Sequence))
            .FirstOrDefaultAsync(run => run.Id == runId && run.TenantId == tenantId && run.GroupConversationId == conversationId, cancellationToken);

    public async Task<IReadOnlyList<AgentRunEntity>> ListForGroupMessagesAsync(
        Guid tenantId, Guid conversationId, IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken)
    {
        if (messageIds.Count == 0) return [];
        return await db.AgentRun.AsNoTracking()
            .Include(run => run.Steps.OrderBy(step => step.Sequence))
            .Where(run => run.TenantId == tenantId && run.GroupConversationId == conversationId &&
                run.GroupMessageId != null && messageIds.Contains(run.GroupMessageId.Value))
            .AsSplitQuery()
            .ToArrayAsync(cancellationToken);
    }
}
