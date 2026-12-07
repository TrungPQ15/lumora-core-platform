using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class NotificationPreferenceRepository(CoreDbContext context)
    : BaseRepository<NotificationPreferenceEntity>(context), INotificationPreferenceRepository
{
    public Task<NotificationPreferenceEntity?> GetByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return _context.NotificationPreference
            .FirstOrDefaultAsync(preference => preference.UserId == userId, cancellationToken);
    }
}