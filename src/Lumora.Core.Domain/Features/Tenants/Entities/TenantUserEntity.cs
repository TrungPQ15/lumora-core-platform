using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class TenantUserEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public TenantUserStatus Status { get; set; } = TenantUserStatus.Invited;
    public bool IsDefault { get; set; }
    public DateTime? JoinedAt { get; set; }
    public DateTime? InvitedAt { get; set; }
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public TenantEntity Tenant { get; set; } = null!;
    public UserEntity User { get; set; } = null!;
    /// <summary>The member's roles in this tenant.</summary>
    public ICollection<TenantUserRoleEntity> Roles { get; set; } = new List<TenantUserRoleEntity>();

    /// <summary>Adds a role to a membership being created or returning; saved with the membership.</summary>
    public void GrantRole(int roleId)
    {
        if (Roles.All(assignment => assignment.RoleId != roleId))
            Roles.Add(new TenantUserRoleEntity { TenantUserId = Id, RoleId = roleId });
    }
}