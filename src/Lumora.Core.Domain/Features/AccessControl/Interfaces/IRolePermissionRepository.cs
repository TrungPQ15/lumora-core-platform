using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;


public interface IRolePermissionRepository : IRepository<RolePermissionEntity>
{
    Task<List<RolePermissionEntity>> ListByRoleIdAsync(
        int roleId,
        CancellationToken cancellationToken);
}