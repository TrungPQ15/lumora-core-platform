using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class RefreshTokenEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Token { get; set; } = string.Empty;
    public DateTime ExpireAt { get; set; } = DateTime.UtcNow.AddDays(1);
    public bool IsRevoked { get; set; } = false;
    public JsonDocument? Metadata { get; set; }
    public Guid UserId { get; set; }
    public UserEntity User { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public RefreshTokenEntity(Guid UserId, string Token)
    {
        this.UserId = UserId;
        this.Token = Token;
    }
}