namespace Lumora.Core.Domain.Entities;

public sealed class DeviceSessionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public UserEntity User { get; set; } = null!;
    public string RefreshTokenHash { get; set; } = string.Empty;
    public string CredentialHash { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public bool IsTrusted { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime AuthenticatedAt { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}
