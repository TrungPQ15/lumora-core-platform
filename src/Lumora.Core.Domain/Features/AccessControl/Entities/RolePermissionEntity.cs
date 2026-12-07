using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class RolePermissionEntity
{
    public int RoleId { get; set; }
    public int PermissionId { get; set; }
    public JsonDocument? Metadata { get; set; }
    public RoleEntity Role { get; set; } = null!;

    public PermissionEntity Permission { get; set; } = null!;
}