using Lumora.Core.Application.Configurations;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Services;

public class RefreshTokenService : IRefreshTokenService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRefreshTokenRepository _refreshTokenRepository;
    private readonly JwtOptions _jwtOptions;

    public RefreshTokenService(
        IRefreshTokenRepository refreshTokenRepository,
        IUnitOfWork unitOfWork,
        IOptions<JwtOptions> jwtOptions)
    {
        _unitOfWork = unitOfWork;
        _refreshTokenRepository = refreshTokenRepository;
        _jwtOptions = jwtOptions.Value;
    }

    public async Task AddAsync(Guid userId, string refreshToken, CancellationToken cancellationToken)
    {
        var expireAt = DateTime.UtcNow.AddDays(_jwtOptions.RefreshTokenExpireDays);
        await _refreshTokenRepository.AddAsync(
            userId,
            refreshToken,
            expireAt,
            cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public Task<RefreshTokenEntity?> GetActiveAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        return _refreshTokenRepository.GetActiveAsync(
            refreshToken,
            cancellationToken);
    }

    public async Task<bool> RevokeAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        var revoked = await _refreshTokenRepository.RevokeAsync(
            refreshToken,
            cancellationToken);
        if (!revoked)
        {
            return false;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
}