namespace Lumora.Core.Domain.Entities;

/// <summary>A role a member holds in one tenant (roles per tenant, 2026-11-26).</summary>
public class TenantUserRoleEntity
{
    public Guid TenantUserId { get; set; }
    public int RoleId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public TenantUserEntity TenantUser { get; set; } = null!;
    public RoleEntity Role { get; set; } = null!;
}
