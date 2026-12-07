using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class UserProviderEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public UserEntity User { get; set; } = null!;

    public string Provider { get; set; } = string.Empty;
    public string ProviderUserId { get; set; } = string.Empty;

    public string? ProviderEmail { get; set; }
    public string? ProviderDisplayName { get; set; }

    public bool IsEmailVerified { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public JsonDocument? Metadata { get; set; }
}