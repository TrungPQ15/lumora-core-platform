using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Infrastructure.Configurations;

public class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermissionEntity>
{
    public void Configure(EntityTypeBuilder<RolePermissionEntity> builder)
    {
        builder.ToTable(AccessControlTableNames.RolePermissions);
        builder.HasKey(rolePermission => new { rolePermission.RoleId, rolePermission.PermissionId });

        builder.HasOne(rolePermission => rolePermission.Role)
          .WithMany(role => role.RolePermissions)
          .HasForeignKey(rolePermission => rolePermission.RoleId)
          .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(rolePermission => rolePermission.Permission)
          .WithMany(permission => permission.RolePermissions)
          .HasForeignKey(rolePermission => rolePermission.PermissionId)
          .OnDelete(DeleteBehavior.Cascade);

        builder.HasData(DefaultGrants());
    }

    /// <summary>
    /// Permissions the built-in Admin never holds: creating, changing, enabling, disabling and deleting
    /// roles (Owner keeps them).
    /// </summary>
    public static readonly IReadOnlySet<string> OwnerOnlyCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        Permissions.Role.Create, Permissions.Role.Update, Permissions.Role.Delete,
        Permissions.Role.Activate, Permissions.Role.Deactivate
    };

    /// <summary>The roles that receive a permission by default: SuperAdmin every platform permission, Owner every
    /// tenant permission, Admin every tenant permission except <see cref="OwnerOnlyCodes"/>.</summary>
    public static IEnumerable<int> DefaultRolesFor(string code, PermissionScope scope)
    {
        if (scope == PermissionScope.Platform)
        {
            yield return DefaultRoles.SuperAdminId;
            yield break;
        }

        yield return DefaultRoles.OwnerId;
        if (!OwnerOnlyCodes.Contains(code)) yield return DefaultRoles.AdminId;
    }

    // Members: chat, billing of their own account, overview, notifications, their settings, the help center. No
    // Ontology.View: the Ontology area is administration (2026-11-14); members confirm agent action proposals in chat
    // through Agent.Chat.
    private static readonly int[] MemberPermissionIds = [30, 55, 57, 62, 63, 64, 65, 80];

    private static RolePermissionEntity[] DefaultGrants() =>
        PermissionConfiguration.CoreSeed()
            .SelectMany(permission => DefaultRolesFor(permission.Code, permission.Scope)
                .Select(roleId => new RolePermissionEntity { RoleId = roleId, PermissionId = permission.Id }))
            .Concat(MemberPermissionIds.Select(id => new RolePermissionEntity { RoleId = DefaultRoles.MemberId, PermissionId = id }))
            .ToArray();
}
