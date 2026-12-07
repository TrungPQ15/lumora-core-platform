using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IRoleRepository : IRepository<RoleEntity>
{
    Task<RoleEntity?> GetByNameAsync(string name, CancellationToken cancellationToken);
    Task<RoleEntity?> GetByIntIdAsync(int roleId, CancellationToken cancellationToken);

    /// <summary>
    /// Roles seen from a tenant: the built-in roles, the tenant's own and, with <paramref name="includePlatform"/>, the
    /// platform roles.
    /// </summary>
    Task<List<RoleEntity>> ListWithPermissionsAsync(
        int page,
        int pageSize,
        string? searchTerm,
        Guid? tenantId,
        bool includePlatform,
        CancellationToken cancellationToken);
    Task<int> CountBySearchAsync(string? searchTerm, Guid? tenantId, bool includePlatform, CancellationToken cancellationToken);

    /// <summary>Whether the name is taken by a built-in or platform role, or by another role of the tenant.</summary>
    Task<bool> NameExistsAsync(
        string name,
        Guid? tenantId,
        int? excludedRoleId,
        CancellationToken cancellationToken);
    Task<bool> HasAssignmentsAsync(int roleId, CancellationToken cancellationToken);
}
