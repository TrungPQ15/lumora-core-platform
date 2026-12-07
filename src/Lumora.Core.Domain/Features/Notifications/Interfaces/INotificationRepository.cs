using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface INotificationRepository : IRepository<NotificationEntity>
{
    Task MarkAllReadAsync(
        Guid userId,
        Guid tenantId,
        DateTime readAt,
        CancellationToken cancellationToken);

    Task<List<NotificationEntity>> ListForUserAsync(
        Guid userId,
        Guid? tenantId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    Task<int> CountForUserAsync(
        Guid userId,
        Guid? tenantId,
        bool unreadOnly,
        CancellationToken cancellationToken);

    Task<NotificationEntity?> GetForUserAsync(
        Guid notificationId,
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken);
}