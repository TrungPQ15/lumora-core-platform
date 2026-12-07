using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentChatSessionRepository(CoreDbContext context)
    : BaseRepository<AgentChatSessionEntity>(context), IAgentChatSessionRepository
{
    public async Task AddUsageAsync(AiUsageRecordEntity usage, CancellationToken cancellationToken) =>
        await _context.Set<AiUsageRecordEntity>().AddAsync(usage, cancellationToken);

    public async Task<IReadOnlyList<AgentChatSessionEntity>> ListForUserAsync(
        Guid tenantId, Guid userId, Guid agentId, DateTime? before, Guid? beforeId,
        int take, CancellationToken cancellationToken) =>
        await _context.Set<AgentChatSessionEntity>()
            .AsNoTracking()
            .Where(session => session.TenantId == tenantId && session.UserId == userId && session.AgentId == agentId)
            .Where(session => !before.HasValue || session.UpdatedAt < before.Value ||
                (session.UpdatedAt == before.Value && session.Id.CompareTo(beforeId!.Value) < 0))
            .OrderByDescending(session => session.UpdatedAt).ThenByDescending(session => session.Id)
            .Take(take)
            .Include(session => session.Messages
                .Where(message => message.TenantId == tenantId && message.Role == Domain.Enums.AgentChatMessageRole.User)
                .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id).Take(1))
            .ToListAsync(cancellationToken);

    public Task<bool> ExistsForUserAsync(
        Guid id, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken) =>
        _context.Set<AgentChatSessionEntity>().AnyAsync(session =>
            session.Id == id && session.TenantId == tenantId && session.UserId == userId && session.AgentId == agentId,
            cancellationToken);

    public async Task<IReadOnlyList<AgentChatMessageEntity>> ListMessagesForUserAsync(
        Guid sessionId, Guid tenantId, Guid userId, Guid agentId, DateTime? before, Guid? beforeId,
        int take, CancellationToken cancellationToken) =>
        await _context.Set<AgentChatMessageEntity>()
            .AsNoTracking()
            .Where(message => message.SessionId == sessionId && message.TenantId == tenantId &&
                message.Session.TenantId == tenantId && message.Session.UserId == userId && message.Session.AgentId == agentId)
            .Where(message => !before.HasValue || message.CreatedAt < before.Value ||
                (message.CreatedAt == before.Value && message.Id.CompareTo(beforeId!.Value) < 0))
            .OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id)
            .Take(take)
            .Include(message => message.Attachments
                .Where(x => x.Status == Domain.Enums.AgentChatAttachmentStatus.Attached))
            .ToListAsync(cancellationToken);

    public Task<AgentChatSessionEntity?> GetByIdForTenantUserAndAgentAsync(
        Guid id,
        Guid tenantId,
        Guid userId,
        Guid agentId,
        CancellationToken cancellationToken = default,
        bool includeMessages = true)
    {
        var query = _context.Set<AgentChatSessionEntity>().AsTracking();
        if (includeMessages)
            query = query.Include(session => session.Messages
                .Where(message => message.TenantId == tenantId)
                .OrderBy(message => message.CreatedAt).ThenBy(message => message.Id))
                .ThenInclude(message => message.Attachments)
                .Include(session => session.Attachments)
                .Include(session => session.Runs)
                // Three collections: one query each instead of a cartesian product.
                .AsSplitQuery();
        return query.FirstOrDefaultAsync(
                session => session.Id == id &&
                    session.TenantId == tenantId &&
                    session.UserId == userId &&
                    session.AgentId == agentId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<AgentChatSessionEntity>> ListConversationCleanupAsync(
        DateTime retryBefore, int limit, CancellationToken cancellationToken) =>
        await _context.Set<AgentChatSessionEntity>().IgnoreQueryFilters().AsTracking()
            .Where(session => session.DeletedAt != null && session.ProviderConversationId != "" &&
                (session.UpdatedAt <= session.DeletedAt || session.UpdatedAt < retryBefore))
            .OrderBy(session => session.UpdatedAt).Take(limit)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentChatSessionEntity>> ListUndeletedForUserAsync(
        Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken) =>
        await _context.Set<AgentChatSessionEntity>().AsTracking()
            .Include(session => session.Messages.Where(message => message.TenantId == tenantId))
            .Include(session => session.Attachments)
            .Include(session => session.Runs)
            .AsSplitQuery()
            .Where(session => session.TenantId == tenantId && session.UserId == userId && session.AgentId == agentId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentChatSessionEntity>> ListForAgentAsync(Guid tenantId, Guid agentId,
        Lumora.Core.Domain.Enums.AgentSessionOrigin origin, int limit, CancellationToken cancellationToken) =>
        await _context.Set<AgentChatSessionEntity>().AsNoTracking()
            .Where(session => session.TenantId == tenantId && session.AgentId == agentId && session.Origin == origin &&
                session.DeletedAt == null)
            .OrderByDescending(session => session.UpdatedAt).Take(limit).ToListAsync(cancellationToken);

    public async Task<AgentChatSessionEntity?> GetForAgentAsync(Guid tenantId, Guid agentId, Guid sessionId,
        CancellationToken cancellationToken) =>
        await _context.Set<AgentChatSessionEntity>().AsNoTracking().Include(session => session.Messages)
            .FirstOrDefaultAsync(session => session.Id == sessionId && session.TenantId == tenantId && session.AgentId == agentId &&
                session.DeletedAt == null, cancellationToken);
}
