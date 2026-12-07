using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class EmailVerificationRepository(CoreDbContext context)
    : BaseRepository<EmailVerificationCodeEntity>(context), IEmailVerificationRepository
{
    public Task<EmailVerificationCodeEntity?> GetLatestActiveAsync(
        Guid userId,
        CancellationToken cancellationToken,
        EmailCodePurpose purpose = EmailCodePurpose.EmailVerification)
    {
        return _context.EmailVerificationCode
            .Where(code => code.UserId == userId && code.Purpose == purpose && !code.IsUsed && code.ExpiresAt > DateTime.UtcNow)
            .OrderByDescending(code => code.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public Task<EmailVerificationCodeEntity?> GetLatestPendingAsync(
        Guid userId,
        CancellationToken cancellationToken,
        EmailCodePurpose purpose = EmailCodePurpose.EmailVerification)
    {
        return _context.EmailVerificationCode
            .Where(code => code.UserId == userId && code.Purpose == purpose && !code.IsUsed)
            .OrderByDescending(code => code.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
