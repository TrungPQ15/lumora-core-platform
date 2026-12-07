using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public class RolePermissionRepository : BaseRepository<RolePermissionEntity>, IRolePermissionRepository
{
    public RolePermissionRepository(CoreDbContext context) : base(context)
    {
        _rolePermissionContext = context;
    }

    private readonly CoreDbContext _rolePermissionContext;

    public Task<List<RolePermissionEntity>> ListByRoleIdAsync(
        int roleId,
        CancellationToken cancellationToken)
    {
        return _rolePermissionContext.RolePermission
            .Where(rolePermission => rolePermission.RoleId == roleId)
            .ToListAsync(cancellationToken);
    }
}