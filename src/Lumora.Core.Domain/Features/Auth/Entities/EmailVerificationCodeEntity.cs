using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public sealed class EmailVerificationCodeEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    // A code only works for what it was sent for: confirming the email or resetting the password.
    public EmailCodePurpose Purpose { get; set; } = EmailCodePurpose.EmailVerification;
    public string CodeHash { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime AvailableAt { get; set; }
    public int FailedAttempts { get; set; }
    public bool IsUsed { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UsedAt { get; set; }

    public UserEntity User { get; set; } = null!;
}
