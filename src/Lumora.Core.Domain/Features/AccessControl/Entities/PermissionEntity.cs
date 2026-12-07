using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class PermissionEntity
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public PermissionScope Scope { get; set; } = PermissionScope.Tenant;
    public JsonDocument? Metadata { get; set; }

    public ICollection<RolePermissionEntity> RolePermissions { get; set; }
      = new List<RolePermissionEntity>();
}
