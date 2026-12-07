using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public class RefreshTokenRepository : IRefreshTokenRepository
{
    private CoreDbContext _context;
    public RefreshTokenRepository(CoreDbContext context)
    {
        _context = context;
    }

    public async Task AddAsync(
        Guid userId,
        string refreshToken,
        DateTime expireAt,
        CancellationToken cancellationToken)
    {
        var data = new RefreshTokenEntity(userId, HashToken(refreshToken))
        {
            ExpireAt = expireAt
        };
        await _context.RefreshToken.AddAsync(data, cancellationToken);
    }

    public Task<RefreshTokenEntity?> GetActiveAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        var tokenHash = HashToken(refreshToken);
        return _context.RefreshToken
            .Include(token => token.User)
            .AsTracking()
            .FirstOrDefaultAsync(
                token => token.Token == tokenHash &&
                         !token.IsRevoked &&
                         token.ExpireAt > DateTime.UtcNow,
                cancellationToken);
    }

    public async Task<bool> RevokeAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        var tokenHash = HashToken(refreshToken);
        var token = await _context.RefreshToken
            .AsTracking()
            .FirstOrDefaultAsync(
                candidate => candidate.Token == tokenHash && !candidate.IsRevoked,
                cancellationToken);
        if (token is null)
        {
            return false;
        }

        token.IsRevoked = true;
        token.UpdatedAt = DateTime.UtcNow;
        return true;
    }

    private static string HashToken(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}