using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IDeviceSessionRepository
{
    Task AddAsync(DeviceSessionEntity session, CancellationToken cancellationToken);
    Task<DeviceSessionEntity?> GetAsync(Guid id, Guid userId, CancellationToken cancellationToken);
    Task<DeviceSessionEntity?> FindByRefreshHashAsync(string hash, CancellationToken cancellationToken);
    Task<IReadOnlyList<DeviceSessionEntity>> ListAsync(Guid userId, DateTime now, CancellationToken cancellationToken);
    Task<bool> RotateAsync(Guid id, string expectedHash, string newHash, DateTime now, DateTime expiresAt, CancellationToken cancellationToken);
    Task<bool> TrustAsync(Guid id, Guid userId, DateTime now, DateTime expiresAt, CancellationToken cancellationToken);
    Task<int> RevokeAsync(Guid userId, Guid? id, Guid? exceptId, DateTime now, CancellationToken cancellationToken);
}
