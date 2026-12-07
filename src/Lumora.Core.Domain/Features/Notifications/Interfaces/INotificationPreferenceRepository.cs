using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface INotificationPreferenceRepository : IRepository<NotificationPreferenceEntity>
{
    Task<NotificationPreferenceEntity?> GetByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken);
}