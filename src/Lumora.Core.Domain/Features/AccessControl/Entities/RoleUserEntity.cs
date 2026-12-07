using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class RoleUserEntity
{
    public Guid UserId { get; set; }
    public int RoleId { get; set; }
    public JsonDocument? Metadata { get; set; }

    public UserEntity User { get; set; } = null!;
    public RoleEntity Role { get; set; } = null!;
}