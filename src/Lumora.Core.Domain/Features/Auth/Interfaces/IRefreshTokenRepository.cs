using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IRefreshTokenRepository
{
    Task AddAsync(
        Guid userId,
        string refreshToken,
        DateTime expireAt,
        CancellationToken cancellationToken);

    Task<RefreshTokenEntity?> GetActiveAsync(
        string refreshToken,
        CancellationToken cancellationToken);

    Task<bool> RevokeAsync(
        string refreshToken,
        CancellationToken cancellationToken);
}