using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentGroupAttachmentRepository(CoreDbContext context) : IAgentGroupAttachmentRepository
{
    private static readonly TimeSpan DraftRetention = TimeSpan.FromHours(1);

    public async Task AddAsync(AgentGroupAttachmentEntity attachment, CancellationToken cancellationToken) =>
        await context.AgentGroupAttachment.AddAsync(attachment, cancellationToken);

    public Task<bool> GroupExistsForOwnerAsync(Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        context.AgentGroup.AnyAsync(group => group.Id == groupId && group.TenantId == tenantId &&
            group.OwnerUserId == userId, cancellationToken);

    public async Task<AgentChatSessionStatus?> GetConversationStatusAsync(
        Guid conversationId, Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        await context.AgentGroupConversation.AsNoTracking()
            .Where(conversation => conversation.Id == conversationId && conversation.GroupId == groupId &&
                conversation.TenantId == tenantId && conversation.UserId == userId)
            .Select(conversation => (AgentChatSessionStatus?)conversation.Status)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<AgentGroupAttachmentEntity?> GetForOwnerAsync(
        Guid id, Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken) =>
        context.AgentGroupAttachment.AsTracking().Include(attachment => attachment.File).FirstOrDefaultAsync(attachment => attachment.Id == id &&
            attachment.TenantId == tenantId && attachment.UserId == userId && attachment.GroupId == groupId,
            cancellationToken);

    public async Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListForOwnerAsync(
        IReadOnlyCollection<Guid> ids, Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken) =>
        await context.AgentGroupAttachment.AsTracking().Include(attachment => attachment.File)
            .Where(attachment => ids.Contains(attachment.Id) && attachment.TenantId == tenantId &&
                attachment.UserId == userId && attachment.GroupId == groupId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListForConversationsAsync(
        Guid tenantId, Guid groupId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
        await context.AgentGroupAttachment.IgnoreQueryFilters().AsTracking().Include(attachment => attachment.File)
            .Where(attachment => attachment.TenantId == tenantId && attachment.GroupId == groupId &&
                attachment.ConversationId != null && conversationIds.Contains(attachment.ConversationId.Value) &&
                (attachment.DeletedAt == null || attachment.CleanupPending))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListForGroupAsync(
        Guid tenantId, Guid groupId, CancellationToken cancellationToken) =>
        await context.AgentGroupAttachment.IgnoreQueryFilters().AsTracking().Include(attachment => attachment.File)
            .Where(attachment => attachment.TenantId == tenantId && attachment.GroupId == groupId &&
                (attachment.DeletedAt == null || attachment.CleanupPending))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListAbandonedDraftsAsync(
        Guid tenantId, Guid userId, Guid groupId, DateTime now, int take, CancellationToken cancellationToken)
    {
        var abandonedBefore = now - DraftRetention;
        return await context.AgentGroupAttachment.IgnoreQueryFilters().AsTracking().Include(attachment => attachment.File)
            .Where(attachment => attachment.TenantId == tenantId && attachment.UserId == userId &&
                attachment.GroupId == groupId &&
                ((attachment.CleanupPending && attachment.UploadExpiresAt < now) ||
                 (attachment.MessageId == null && attachment.Status != AgentChatAttachmentStatus.Deleted &&
                  attachment.UploadExpiresAt < abandonedBefore)))
            .OrderBy(attachment => attachment.CreatedAt)
            .Take(take)
            .ToListAsync(cancellationToken);
    }
}
