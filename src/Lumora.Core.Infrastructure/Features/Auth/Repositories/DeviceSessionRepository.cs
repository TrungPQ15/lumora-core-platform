using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class DeviceSessionRepository(CoreDbContext context) : IDeviceSessionRepository
{
    public async Task AddAsync(DeviceSessionEntity session, CancellationToken cancellationToken) =>
        await context.Set<DeviceSessionEntity>().AddAsync(session, cancellationToken);

    public Task<DeviceSessionEntity?> GetAsync(Guid id, Guid userId, CancellationToken cancellationToken) =>
        context.Set<DeviceSessionEntity>().AsNoTracking().Include(session => session.User)
            .SingleOrDefaultAsync(session => session.Id == id && session.UserId == userId, cancellationToken);

    public Task<DeviceSessionEntity?> FindByRefreshHashAsync(string hash, CancellationToken cancellationToken) =>
        context.Set<DeviceSessionEntity>().AsNoTracking().Include(session => session.User)
            .SingleOrDefaultAsync(session => session.RefreshTokenHash == hash, cancellationToken);

    public async Task<IReadOnlyList<DeviceSessionEntity>> ListAsync(
        Guid userId, DateTime now, CancellationToken cancellationToken) =>
        await context.Set<DeviceSessionEntity>().AsNoTracking().Include(session => session.User)
            .Where(session => session.UserId == userId && session.RevokedAt == null && session.ExpiresAt > now)
            .OrderByDescending(session => session.LastSeenAt).ToArrayAsync(cancellationToken);

    public async Task<bool> RotateAsync(Guid id, string expectedHash, string newHash,
        DateTime now, DateTime expiresAt, CancellationToken cancellationToken) =>
        await context.Set<DeviceSessionEntity>()
            .Where(session => session.Id == id && session.RefreshTokenHash == expectedHash &&
                session.RevokedAt == null && session.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.RefreshTokenHash, newHash)
                .SetProperty(session => session.LastSeenAt, now)
                .SetProperty(session => session.ExpiresAt, expiresAt), cancellationToken) == 1;

    public async Task<bool> TrustAsync(Guid id, Guid userId, DateTime now, DateTime expiresAt, CancellationToken cancellationToken) =>
        await context.Set<DeviceSessionEntity>()
            .Where(session => session.Id == id && session.UserId == userId &&
                session.RevokedAt == null && session.ExpiresAt > now &&
                session.AuthenticatedAt >= now.AddMinutes(-10))
            .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.IsTrusted, true)
                .SetProperty(session => session.ExpiresAt, expiresAt), cancellationToken) == 1;

    public Task<int> RevokeAsync(Guid userId, Guid? id, Guid? exceptId, DateTime now, CancellationToken cancellationToken) =>
        context.Set<DeviceSessionEntity>()
            .Where(session => session.UserId == userId && session.RevokedAt == null &&
                (!id.HasValue || session.Id == id) && (!exceptId.HasValue || session.Id != exceptId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(session => session.RevokedAt, now), cancellationToken);
}
