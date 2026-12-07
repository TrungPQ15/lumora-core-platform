using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class UserEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public string Email { get; set; } = string.Empty;

    public string? FirstName { get; set; } = string.Empty;
    public string? MiddleName { get; set; }
    public string? LastName { get; set; } = string.Empty;
    public string? FullName { get; private set; }
    public string? PasswordHash { get; set; }
    /// <summary>The profile picture in private blob storage (users/{userId}/avatar/{imageId}.{ext}); null when none.</summary>
    public string? AvatarBlobContainer { get; set; }
    public string? AvatarBlobName { get; set; }
    public bool IsVerified { get; set; } = false;
    public bool IsActive { get; set; } = false;
    // In the trash since (deletion and retention, 2026-11-26): hidden, restorable until its retention period deletes it.
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public bool TwoFactorEnabled { get; set; }
    public string? TwoFactorSecretProtected { get; set; }
    public string? TwoFactorPendingSecretProtected { get; set; }
    public DateTime? TwoFactorPendingExpiresAt { get; set; }
    public DateTime? TwoFactorConfirmedAt { get; set; }
    public long? TwoFactorLastAcceptedTimeStep { get; set; }
    public int TwoFactorSetupFailedAttempts { get; set; }
    public string? TwoFactorChallengeHash { get; set; }
    public DateTime? TwoFactorChallengeExpiresAt { get; set; }
    public Guid? TwoFactorChallengeTenantId { get; set; }
    public int TwoFactorChallengeFailedAttempts { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public JsonDocument? Metadata { get; set; }

    public ICollection<RefreshTokenEntity> RefreshTokens { get; set; } = new List<RefreshTokenEntity>();
    public ICollection<UserProviderEntity> UserProvider { get; set; } = new List<UserProviderEntity>();
    public ICollection<AgentEntity> Agents { get; set; } = new List<AgentEntity>();
    public ICollection<PaymentEntity> Payments { get; set; } = new List<PaymentEntity>();
}