using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

/// <summary>
/// Nobody manages more power than they hold (2026-12-06). A person's power is the set of permissions they hold; a
/// caller may change a role, or the roles, status or membership of a person, only when that role's or person's
/// permissions are all among the caller's. "Manage roles" or "Manage platform roles" alone is not enough to take
/// anything from a SuperAdmin or an Owner. Two people of equal power may manage each other.
/// </summary>
public interface IAuthorityGuard
{
    /// <summary>The caller holds every one of <paramref name="permissionCodes"/>.</summary>
    bool Holds(IEnumerable<string> permissionCodes);

    /// <summary>The caller holds every permission of the role (loaded with its permissions).</summary>
    bool HoldsRole(RoleEntity role);

    /// <summary>
    /// The caller holds every permission of <paramref name="userId"/>: their platform roles and, when
    /// <paramref name="tenantId"/> is given, their roles in that tenant. Always true for the caller themselves.
    /// </summary>
    Task<bool> CoversUserAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);

    /// <summary>The caller holds every permission of the role with <paramref name="roleId"/> (for example Owner).</summary>
    Task<bool> HoldsRoleAsync(int roleId, CancellationToken cancellationToken);
}

public sealed class AuthorityGuard(ICurrentUser currentUser, IUserRoleRepository userRoles) : IAuthorityGuard
{
    private HashSet<string> Held => currentUser.Permissions.ToHashSet(StringComparer.Ordinal);

    public bool Holds(IEnumerable<string> permissionCodes)
    {
        var held = Held;
        return permissionCodes.All(held.Contains);
    }

    public bool HoldsRole(RoleEntity role) =>
        role.RolePermissions.All(grant => grant.Permission is not null) &&
        Holds(role.RolePermissions.Select(grant => grant.Permission.Code));

    public async Task<bool> CoversUserAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken) =>
        currentUser.UserId == userId ||
        Holds(await userRoles.ListPermissionCodesByUserIdAsync(userId, tenantId, cancellationToken));

    public async Task<bool> HoldsRoleAsync(int roleId, CancellationToken cancellationToken) =>
        Holds(await userRoles.ListRolePermissionCodesAsync(roleId, cancellationToken));
}
