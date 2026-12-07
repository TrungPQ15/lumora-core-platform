using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Services;

public interface IRefreshTokenService
{
    Task AddAsync(Guid userId, string refreshToken, CancellationToken cancellationToken);

    Task<RefreshTokenEntity?> GetActiveAsync(
        string refreshToken,
        CancellationToken cancellationToken);

    Task<bool> RevokeAsync(
        string refreshToken,
        CancellationToken cancellationToken);
}