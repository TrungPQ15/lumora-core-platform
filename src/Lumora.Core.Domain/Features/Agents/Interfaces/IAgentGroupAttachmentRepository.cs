using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentGroupAttachmentRepository
{
    Task AddAsync(AgentGroupAttachmentEntity attachment, CancellationToken cancellationToken);
    Task<bool> GroupExistsForOwnerAsync(Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken);
    Task<AgentChatSessionStatus?> GetConversationStatusAsync(
        Guid conversationId, Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken);
    Task<AgentGroupAttachmentEntity?> GetForOwnerAsync(
        Guid id, Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListForOwnerAsync(
        IReadOnlyCollection<Guid> ids, Guid tenantId, Guid userId, Guid groupId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListForConversationsAsync(
        Guid tenantId, Guid groupId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListForGroupAsync(
        Guid tenantId, Guid groupId, CancellationToken cancellationToken);
    Task<IReadOnlyList<AgentGroupAttachmentEntity>> ListAbandonedDraftsAsync(
        Guid tenantId, Guid userId, Guid groupId, DateTime now, int take, CancellationToken cancellationToken);
}
