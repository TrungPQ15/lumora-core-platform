using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentChatAttachmentRepository(CoreDbContext db) : IAgentChatAttachmentRepository
{
    public async Task AddAsync(AgentChatAttachmentEntity attachment, CancellationToken cancellationToken) =>
        await db.AgentChatAttachment.AddAsync(attachment, cancellationToken);

    public Task<AgentChatAttachmentEntity?> GetForOwnerAsync(
        Guid id, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken) =>
        db.AgentChatAttachment.AsTracking().Include(x => x.File).FirstOrDefaultAsync(x => x.Id == id &&
            x.TenantId == tenantId && x.UserId == userId && x.AgentId == agentId, cancellationToken);

    public async Task<IReadOnlyList<AgentChatAttachmentEntity>> ListForSessionAsync(
        Guid sessionId, Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken) =>
        await db.AgentChatAttachment.IgnoreQueryFilters().AsTracking().Include(x => x.File).Where(x => x.SessionId == sessionId &&
            x.TenantId == tenantId && x.UserId == userId && x.AgentId == agentId).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<(Guid TenantId, Guid UserId, Guid AgentId)>> ListPendingCleanupOwnersAsync(
        DateTime now, int limit, CancellationToken cancellationToken) =>
        (await db.AgentChatAttachment.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.CleanupPending && x.UploadExpiresAt < now)
            .Select(x => new { x.TenantId, x.UserId, x.AgentId }).Distinct().Take(limit)
            .ToListAsync(cancellationToken))
        .Select(owner => (owner.TenantId, owner.UserId, owner.AgentId)).ToArray();

    public async Task<IReadOnlyList<AgentChatAttachmentEntity>> ListCleanupAsync(
        Guid tenantId, Guid userId, Guid agentId, DateTime now, CancellationToken cancellationToken) =>
        await db.AgentChatAttachment.IgnoreQueryFilters().AsTracking().Include(x => x.File).Where(x => x.TenantId == tenantId &&
            x.UserId == userId && x.AgentId == agentId && x.UploadExpiresAt < now &&
            (x.CleanupPending || (x.MessageId == null && x.Status != AgentChatAttachmentStatus.Deleted &&
                x.CreatedAt < now.AddHours(-24))))
            .OrderBy(x => x.CreatedAt).Take(100).ToArrayAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentChatAttachmentEntity>> ListLiveForAgentAsync(Guid tenantId, Guid agentId, int limit,
        CancellationToken cancellationToken) =>
        await db.AgentChatAttachment.IgnoreQueryFilters().AsTracking().Include(x => x.File)
            .Where(x => x.TenantId == tenantId && x.AgentId == agentId && x.Status != AgentChatAttachmentStatus.Deleted)
            .OrderBy(x => x.CreatedAt).Take(limit).ToArrayAsync(cancellationToken);

    public async Task<bool> TrySaveChangesAsync(
        IReadOnlyCollection<AgentChatAttachmentEntity> attachments, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            foreach (var attachment in attachments)
                await db.Entry(attachment).ReloadAsync(cancellationToken);
            return false;
        }
    }
}
