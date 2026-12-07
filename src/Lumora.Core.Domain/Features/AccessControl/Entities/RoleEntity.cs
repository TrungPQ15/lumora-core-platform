using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class RoleEntity
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    /// <summary>Platform roles are given to accounts; tenant roles to members of a tenant.</summary>
    public PermissionScope Scope { get; set; } = PermissionScope.Tenant;
    /// <summary>The tenant that made this role; null for built-in tenant roles (every tenant) and platform roles.</summary>
    public Guid? TenantId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public JsonDocument? Metadata { get; set; }

    public ICollection<RolePermissionEntity> RolePermissions { get; set; }
      = new List<RolePermissionEntity>();
    public ICollection<UserRoleEntity> UserRoles { get; set; }
      = new List<UserRoleEntity>();

    public bool IsBuiltIn => TenantId is null && Scope == PermissionScope.Tenant;
}
