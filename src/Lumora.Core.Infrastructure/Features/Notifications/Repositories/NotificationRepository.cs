using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class NotificationRepository(CoreDbContext context)
    : BaseRepository<NotificationEntity>(context), INotificationRepository
{
    public async Task MarkAllReadAsync(
        Guid userId,
        Guid tenantId,
        DateTime readAt,
        CancellationToken cancellationToken)
    {
        await _context.Notification
            .Where(notification => notification.UserId == userId &&
                notification.TenantId == tenantId && !notification.IsRead)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(notification => notification.IsRead, true)
                .SetProperty(notification => notification.ReadAt, readAt),
                cancellationToken);
    }

    public Task<List<NotificationEntity>> ListForUserAsync(
        Guid userId,
        Guid? tenantId,
        bool unreadOnly,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = _context.Notification
            .AsNoTracking()
            .Where(notification =>
                notification.UserId == userId && notification.TenantId == tenantId);
        if (unreadOnly)
        {
            query = query.Where(notification => !notification.IsRead);
        }

        return query
            .OrderByDescending(notification => notification.CreatedAt)
            .ThenByDescending(notification => notification.Id)
            .Skip((int)Math.Min((long)(page - 1) * pageSize, int.MaxValue))
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountForUserAsync(
        Guid userId,
        Guid? tenantId,
        bool unreadOnly,
        CancellationToken cancellationToken)
    {
        var query = _context.Notification
            .AsNoTracking()
            .Where(notification =>
                notification.UserId == userId && notification.TenantId == tenantId);
        if (unreadOnly)
        {
            query = query.Where(notification => !notification.IsRead);
        }

        return query.CountAsync(cancellationToken);
    }

    public Task<NotificationEntity?> GetForUserAsync(
        Guid notificationId,
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken)
    {
        return _context.Notification
            .FirstOrDefaultAsync(
                notification => notification.Id == notificationId &&
                    notification.UserId == userId &&
                    notification.TenantId == tenantId,
                cancellationToken);
    }
}