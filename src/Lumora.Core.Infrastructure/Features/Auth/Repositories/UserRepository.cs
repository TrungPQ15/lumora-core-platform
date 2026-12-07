using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Data;
using Npgsql;

namespace Lumora.Core.Infrastructure.Repositories;

public class UserRepository : BaseRepository<UserEntity>, IUserRepository
{
    private readonly IEnumerable<IUserDataReference> _productReferences;

    public UserRepository(CoreDbContext context, IEnumerable<IUserDataReference> productReferences) : base(context)
    {
        _productReferences = productReferences;
    }

    public async Task<bool> TryDeleteUnusedAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        // Guard cascading relationships too: deleting an account must never erase business history.
        if (await _context.TenantUser.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.Agent.AnyAsync(x => x.CreatedByUserId == userId, cancellationToken) ||
            await _context.AgentKnowledgeFile.AnyAsync(x => x.UploadedByUserId == userId, cancellationToken) ||
            await _context.AgentChatSession.IgnoreQueryFilters().AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.AgentChatAttachment.IgnoreQueryFilters().AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.AiUsageRecord.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.Payment.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.PaymentAuditLog.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.Subscription.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.AuditLog.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await _context.Notification.AnyAsync(x => x.UserId == userId, cancellationToken) ||
            await HasProductDataAsync(userId, cancellationToken))
            return false;

        try
        {
            var deleted = await _context.User.Where(x => x.Id == userId && !x.IsActive)
                .ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return deleted == 1;
        }
        catch (PostgresException exception) when (
            exception.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.SerializationFailure)
        {
            return false;
        }
    }

    public async Task<UserEntity?> GetUserAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        var normalizedEmail = email.Trim().ToUpperInvariant();
        // A deleted account (in the trash) still owns its email: sign-in finds it inactive, sign-up finds it taken.
        return await _context.User.IgnoreQueryFilters().FirstOrDefaultAsync(
            account => account.Email.ToUpper() == normalizedEmail,
            cancellationToken);
    }

    public async Task RevokeSessionsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var sessions = await _context.RefreshToken.AsTracking()
            .Where(token => token.UserId == userId && !token.IsRevoked)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            session.IsRevoked = true;
            session.UpdatedAt = DateTime.UtcNow;
        }

        var devices = await _context.DeviceSession.AsTracking()
            .Where(device => device.UserId == userId && device.RevokedAt == null)
            .ToListAsync(cancellationToken);
        foreach (var device in devices)
            device.RevokedAt = DateTime.UtcNow;
    }

    public Task<UserEntity?> GetActiveTwoFactorChallengeAsync(
        string challengeHash,
        DateTime now,
        CancellationToken cancellationToken)
    {
        return _context.User
            .FirstOrDefaultAsync(
                user => user.TwoFactorChallengeHash == challengeHash &&
                        user.TwoFactorChallengeExpiresAt > now &&
                        user.TwoFactorChallengeFailedAttempts < 5 &&
                        user.TwoFactorEnabled &&
                        user.IsActive &&
                        user.IsVerified,
                cancellationToken);
    }

    public Task<int> RecordTwoFactorChallengeFailureAsync(
        Guid userId,
        string challengeHash,
        DateTime now,
        int maximumAttempts,
        CancellationToken cancellationToken)
    {
        return _context.User
            .Where(user => user.Id == userId &&
                           user.TwoFactorChallengeHash == challengeHash &&
                           user.TwoFactorChallengeExpiresAt > now &&
                           user.TwoFactorChallengeFailedAttempts < maximumAttempts)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        user => user.TwoFactorChallengeFailedAttempts,
                        user => user.TwoFactorChallengeFailedAttempts + 1)
                    .SetProperty(
                        user => user.TwoFactorChallengeHash,
                        user => user.TwoFactorChallengeFailedAttempts + 1 >= maximumAttempts
                            ? null
                            : user.TwoFactorChallengeHash)
                    .SetProperty(
                        user => user.TwoFactorChallengeExpiresAt,
                        user => user.TwoFactorChallengeFailedAttempts + 1 >= maximumAttempts
                            ? null
                            : user.TwoFactorChallengeExpiresAt)
                    .SetProperty(
                        user => user.TwoFactorChallengeTenantId,
                        user => user.TwoFactorChallengeFailedAttempts + 1 >= maximumAttempts
                            ? null
                            : user.TwoFactorChallengeTenantId),
                cancellationToken);
    }

    public async Task<bool> TryConsumeTwoFactorChallengeAsync(
        Guid userId,
        string challengeHash,
        DateTime now,
        long acceptedTimeStep,
        CancellationToken cancellationToken)
    {
        var affectedRows = await _context.User
            .Where(user => user.Id == userId &&
                           user.TwoFactorChallengeHash == challengeHash &&
                           user.TwoFactorChallengeExpiresAt > now &&
                           user.TwoFactorEnabled &&
                           user.IsActive &&
                           user.IsVerified &&
                           (user.TwoFactorLastAcceptedTimeStep == null ||
                            user.TwoFactorLastAcceptedTimeStep < acceptedTimeStep))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(user => user.TwoFactorLastAcceptedTimeStep, acceptedTimeStep)
                    .SetProperty(user => user.TwoFactorChallengeHash, (string?)null)
                    .SetProperty(user => user.TwoFactorChallengeExpiresAt, (DateTime?)null)
                    .SetProperty(user => user.TwoFactorChallengeTenantId, (Guid?)null)
                    .SetProperty(user => user.TwoFactorChallengeFailedAttempts, 0),
                cancellationToken);
        return affectedRows == 1;
    }

    public Task<int> RecordTwoFactorSetupFailureAsync(
        Guid userId,
        DateTime now,
        int maximumAttempts,
        CancellationToken cancellationToken)
    {
        return _context.User
            .Where(user => user.Id == userId &&
                           user.TwoFactorPendingSecretProtected != null &&
                           user.TwoFactorPendingExpiresAt > now &&
                           user.TwoFactorSetupFailedAttempts < maximumAttempts)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        user => user.TwoFactorSetupFailedAttempts,
                        user => user.TwoFactorSetupFailedAttempts + 1)
                    .SetProperty(
                        user => user.TwoFactorPendingSecretProtected,
                        user => user.TwoFactorSetupFailedAttempts + 1 >= maximumAttempts
                            ? null
                            : user.TwoFactorPendingSecretProtected)
                    .SetProperty(
                        user => user.TwoFactorPendingExpiresAt,
                        user => user.TwoFactorSetupFailedAttempts + 1 >= maximumAttempts
                            ? null
                            : user.TwoFactorPendingExpiresAt),
                cancellationToken);
    }

    public async Task<bool> TryEnableTwoFactorAsync(
        Guid userId,
        string expectedPendingSecret,
        DateTime now,
        long acceptedTimeStep,
        CancellationToken cancellationToken)
    {
        var affectedRows = await _context.User
            .Where(user => user.Id == userId &&
                           user.IsActive &&
                           user.IsVerified &&
                           !user.TwoFactorEnabled &&
                           user.TwoFactorPendingSecretProtected == expectedPendingSecret &&
                           user.TwoFactorPendingExpiresAt > now)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(user => user.TwoFactorEnabled, true)
                    .SetProperty(user => user.TwoFactorSecretProtected, expectedPendingSecret)
                    .SetProperty(user => user.TwoFactorPendingSecretProtected, (string?)null)
                    .SetProperty(user => user.TwoFactorPendingExpiresAt, (DateTime?)null)
                    .SetProperty(user => user.TwoFactorConfirmedAt, now)
                    .SetProperty(user => user.TwoFactorLastAcceptedTimeStep, acceptedTimeStep)
                    .SetProperty(user => user.TwoFactorSetupFailedAttempts, 0),
                cancellationToken);
        return affectedRows == 1;
    }

    public async Task<bool> TryDisableTwoFactorAsync(
        Guid userId,
        long acceptedTimeStep,
        CancellationToken cancellationToken)
    {
        var affectedRows = await _context.User
            .Where(user => user.Id == userId &&
                           user.IsActive &&
                           user.IsVerified &&
                           user.TwoFactorEnabled &&
                           user.TwoFactorSecretProtected != null &&
                           (user.TwoFactorLastAcceptedTimeStep == null ||
                            user.TwoFactorLastAcceptedTimeStep < acceptedTimeStep))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(user => user.TwoFactorEnabled, false)
                    .SetProperty(user => user.TwoFactorSecretProtected, (string?)null)
                    .SetProperty(user => user.TwoFactorPendingSecretProtected, (string?)null)
                    .SetProperty(user => user.TwoFactorPendingExpiresAt, (DateTime?)null)
                    .SetProperty(user => user.TwoFactorConfirmedAt, (DateTime?)null)
                    .SetProperty(user => user.TwoFactorLastAcceptedTimeStep, acceptedTimeStep)
                    .SetProperty(user => user.TwoFactorSetupFailedAttempts, 0),
                cancellationToken);
        return affectedRows == 1;
    }

    private async Task<bool> HasProductDataAsync(Guid userId, CancellationToken cancellationToken)
    {
        foreach (var reference in _productReferences)
        {
            if (await reference.HasUserDataAsync(userId, cancellationToken)) return true;
        }

        return false;
    }
}
