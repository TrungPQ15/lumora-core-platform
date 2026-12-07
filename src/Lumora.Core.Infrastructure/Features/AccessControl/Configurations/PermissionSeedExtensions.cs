using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Configurations;

/// <summary>A product permission row, its scope and the extra default roles that receive it.</summary>
public sealed class ProductPermissionSeed
{
    /// <summary>A tenant permission (held through roles in a tenant).</summary>
    public ProductPermissionSeed(int id, string code, string type, params int[] grantedRoleIds)
        : this(id, code, type, PermissionScope.Tenant, grantedRoleIds)
    {
    }

    public ProductPermissionSeed(int id, string code, string type, PermissionScope scope, params int[] grantedRoleIds)
    {
        Id = id;
        Code = code;
        Type = type;
        Scope = scope;
        GrantedRoleIds = grantedRoleIds;
    }

    public int Id { get; }
    public string Code { get; }
    public string Type { get; }
    public PermissionScope Scope { get; }
    public IReadOnlyList<int> GrantedRoleIds { get; }
}

public static class PermissionSeedExtensions
{
    /// <summary>
    /// Seeds a product's permissions and their default role grants next to the Core rows. Call it from
    /// the product context's <c>OnModelCreating</c> after <c>base.OnModelCreating</c>. Permission IDs are
    /// shared by Core and the product in one database: never reuse or change an ID. New product
    /// permissions take IDs from 1000 up (Lumora Language keeps its earlier IDs).
    /// A platform permission goes to SuperAdmin; a tenant permission to Owner and Admin. The extra roles named in the
    /// seed (for example Member) are added when their scope matches; a role of the other scope is ignored.
    /// </summary>
    public static ModelBuilder HasPermissionSeed(this ModelBuilder modelBuilder, params ProductPermissionSeed[] permissions)
    {
        modelBuilder.Entity<PermissionEntity>().HasData(permissions.Select(permission =>
            new PermissionEntity { Id = permission.Id, Code = permission.Code, Type = permission.Type, Scope = permission.Scope }));
        modelBuilder.Entity<RolePermissionEntity>().HasData(permissions.SelectMany(permission =>
            RolePermissionConfiguration.DefaultRolesFor(permission.Code, permission.Scope)
                .Concat(permission.GrantedRoleIds.Where(roleId => ScopeOf(roleId) == permission.Scope))
                .Distinct()
                .Select(roleId => new RolePermissionEntity { RoleId = roleId, PermissionId = permission.Id })));
        return modelBuilder;
    }

    // Only the seeded roles can be named here (product seeds run before any custom role exists).
    private static PermissionScope? ScopeOf(int roleId) => roleId switch
    {
        DefaultRoles.SuperAdminId => PermissionScope.Platform,
        DefaultRoles.MemberId or DefaultRoles.OwnerId or DefaultRoles.AdminId => PermissionScope.Tenant,
        _ => null
    };
}
