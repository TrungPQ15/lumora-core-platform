namespace Lumora.Core.Domain.Entities;

public sealed class NotificationPreferenceEntity
{
    public Guid UserId { get; set; }
    public bool InAppEnabled { get; set; } = true;
    public bool EmailEnabled { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public UserEntity User { get; set; } = null!;
}