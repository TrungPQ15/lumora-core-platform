using System.Text.Json;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>
/// Role assignments (roles per tenant, 2026-11-26): platform roles are given to the account (<c>UserRoles</c>), tenant
/// roles to a membership (<c>TenantUserRoles</c>).
/// </summary>
public interface IUserRoleRepository : IRepository<UserRoleEntity>
{
    /// <summary>
    /// With a tenant: whether an active member of it can still see users and assign roles there. Without: whether an
    /// active account can still manage platform roles.
    /// </summary>
    Task<bool> HasActiveAdministratorAsync(Guid? tenantId, CancellationToken cancellationToken = default);

    /// <summary>The account's platform permissions, plus its permissions in the tenant while its membership is active.</summary>
    Task<List<string>> ListPermissionCodesByUserIdAsync(
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    Task<List<string>> ListRoleNamesByUserIdAsync(
        Guid userId,
        Guid? tenantId,
        CancellationToken cancellationToken = default);

    Task<List<UserRoleEntity>> ListByUserIdRawSqlAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    Task<int> InsertRawSqlAsync(
        UserRoleEntity userRole,
        CancellationToken cancellationToken = default);

    Task<int> UpdateMetadataRawSqlAsync(
        Guid userId,
        int roleId,
        JsonDocument? metadata,
        CancellationToken cancellationToken = default);

    Task<int> DeleteRawSqlAsync(
        Guid userId,
        int roleId,
        CancellationToken cancellationToken = default);

    Task<List<int>> ListTenantRoleIdsAsync(Guid tenantUserId, CancellationToken cancellationToken = default);

    /// <summary>False when the member already has the role.</summary>
    Task<bool> AddTenantRoleAsync(Guid tenantUserId, int roleId, CancellationToken cancellationToken = default);

    Task<int> RemoveTenantRoleAsync(Guid tenantUserId, int roleId, CancellationToken cancellationToken = default);

    Task<int> RemoveTenantRolesAsync(Guid tenantUserId, CancellationToken cancellationToken = default);

    /// <summary>The permission codes a role grants.</summary>
    Task<List<string>> ListRolePermissionCodesAsync(int roleId, CancellationToken cancellationToken = default);
}
