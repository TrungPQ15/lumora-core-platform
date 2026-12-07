using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public record Token(string AccessToken, string RefreshToken);

public interface IUserRepository : IRepository<UserEntity>
{
    Task<bool> TryDeleteUnusedAsync(Guid userId, CancellationToken cancellationToken);
    Task RevokeSessionsAsync(Guid userId, CancellationToken cancellationToken);
    Task<UserEntity?> GetUserAsync(string email, CancellationToken cancellationToken);
    Task<UserEntity?> GetActiveTwoFactorChallengeAsync(
        string challengeHash,
        DateTime now,
        CancellationToken cancellationToken);
    Task<int> RecordTwoFactorChallengeFailureAsync(
        Guid userId,
        string challengeHash,
        DateTime now,
        int maximumAttempts,
        CancellationToken cancellationToken);
    Task<bool> TryConsumeTwoFactorChallengeAsync(
        Guid userId,
        string challengeHash,
        DateTime now,
        long acceptedTimeStep,
        CancellationToken cancellationToken);
    Task<int> RecordTwoFactorSetupFailureAsync(
        Guid userId,
        DateTime now,
        int maximumAttempts,
        CancellationToken cancellationToken);
    Task<bool> TryEnableTwoFactorAsync(
        Guid userId,
        string expectedPendingSecret,
        DateTime now,
        long acceptedTimeStep,
        CancellationToken cancellationToken);
    Task<bool> TryDisableTwoFactorAsync(
        Guid userId,
        long acceptedTimeStep,
        CancellationToken cancellationToken);
}