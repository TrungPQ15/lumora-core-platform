using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public class RoleRepository : BaseRepository<RoleEntity>, IRoleRepository
{
    public RoleRepository(CoreDbContext context) : base(context)
    {
        _roleContext = context;
    }

    private readonly CoreDbContext _roleContext;

    public Task<RoleEntity?> GetByNameAsync(
        string name,
        CancellationToken cancellationToken)
    {
        return _roleContext.Role
            .AsNoTracking()
            .SingleOrDefaultAsync(role => role.Name == name, cancellationToken);
    }

    public Task<RoleEntity?> GetByIntIdAsync(
        int roleId,
        CancellationToken cancellationToken)
    {
        return _roleContext.Role
            .Include(role => role.RolePermissions)
            .ThenInclude(rolePermission => rolePermission.Permission)
            .SingleOrDefaultAsync(role => role.Id == roleId, cancellationToken);
    }

    public Task<List<RoleEntity>> ListWithPermissionsAsync(
        int page,
        int pageSize,
        string? searchTerm,
        Guid? tenantId,
        bool includePlatform,
        CancellationToken cancellationToken)
    {
        return Visible(searchTerm, tenantId, includePlatform)
            .Include(role => role.RolePermissions)
            .ThenInclude(rolePermission => rolePermission.Permission)
            .AsNoTracking()
            .OrderBy(role => role.Scope == PermissionScope.Platform ? 0 : role.TenantId == null ? 1 : 2)
            .ThenBy(role => role.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
    }

    public Task<int> CountBySearchAsync(
        string? searchTerm,
        Guid? tenantId,
        bool includePlatform,
        CancellationToken cancellationToken)
    {
        return Visible(searchTerm, tenantId, includePlatform).CountAsync(cancellationToken);
    }

    public Task<bool> NameExistsAsync(
        string name,
        Guid? tenantId,
        int? excludedRoleId,
        CancellationToken cancellationToken)
    {
        var normalizedName = name.Trim().ToUpper();
        return _roleContext.Role.AnyAsync(
            role => role.Name.ToUpper() == normalizedName &&
                (role.TenantId == null || role.TenantId == tenantId) &&
                (!excludedRoleId.HasValue || role.Id != excludedRoleId.Value),
            cancellationToken);
    }

    public async Task<bool> HasAssignmentsAsync(
        int roleId,
        CancellationToken cancellationToken)
    {
        return await _roleContext.UserRole.AnyAsync(userRole => userRole.RoleId == roleId, cancellationToken) ||
            await _roleContext.TenantUserRole.AnyAsync(assignment => assignment.RoleId == roleId, cancellationToken);
    }

    private IQueryable<RoleEntity> Visible(string? searchTerm, Guid? tenantId, bool includePlatform)
    {
        var query = _roleContext.Role.Where(role =>
            (role.Scope == PermissionScope.Tenant && (role.TenantId == null || role.TenantId == tenantId)) ||
            (includePlatform && role.Scope == PermissionScope.Platform));
        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            var normalizedSearchTerm = searchTerm.Trim().ToUpperInvariant();
            query = query.Where(role =>
                role.Name.ToUpper().Contains(normalizedSearchTerm) ||
                role.Description.ToUpper().Contains(normalizedSearchTerm));
        }

        return query;
    }
}
