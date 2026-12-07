using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Infrastructure.Repositories;

public class UserRoleRepository : BaseRepository<UserRoleEntity>, IUserRoleRepository
{
    public UserRoleRepository(CoreDbContext context) : base(context)
    {
    }

    // Who can still restore access: in a tenant, someone who sees users and assigns roles there; on the platform,
    // someone who manages platform roles.
    private static readonly string[] TenantRecoveryPermissions =
        [Permissions.Role.View, Permissions.Role.Assign, Permissions.User.View];

    public async Task<bool> HasActiveAdministratorAsync(Guid? tenantId, CancellationToken cancellationToken = default)
    {
        if (tenantId is not Guid tenant)
        {
            return await _context.UserRole
                .Where(assignment => assignment.User.IsActive && assignment.User.IsVerified && assignment.Role.IsActive &&
                    assignment.Role.Scope == PermissionScope.Platform)
                .AnyAsync(assignment => assignment.Role.RolePermissions
                    .Any(grant => grant.Permission.Code == Permissions.Role.ManagePlatformRoles), cancellationToken);
        }

        return await TenantAssignments(tenant)
            .Where(assignment => assignment.TenantUser.User.IsActive && assignment.TenantUser.User.IsVerified)
            .SelectMany(assignment => assignment.Role.RolePermissions
                .Select(grant => new { assignment.TenantUser.UserId, grant.Permission.Code }))
            .Where(grant => TenantRecoveryPermissions.Contains(grant.Code))
            .GroupBy(grant => grant.UserId)
            .AnyAsync(grants => grants.Select(grant => grant.Code).Distinct().Count() == TenantRecoveryPermissions.Length,
                cancellationToken);
    }

    public async Task<List<string>> ListPermissionCodesByUserIdAsync(
      Guid userId,
      Guid? tenantId,
      CancellationToken cancellationToken = default)
    {
        var codes = PlatformAssignments(userId)
            .SelectMany(assignment => assignment.Role.RolePermissions
                .Where(grant => grant.Permission.Scope == PermissionScope.Platform)
                .Select(grant => grant.Permission.Code));
        if (tenantId is Guid tenant)
        {
            codes = codes.Concat(TenantAssignments(tenant)
                .Where(assignment => assignment.TenantUser.UserId == userId)
                .SelectMany(assignment => assignment.Role.RolePermissions
                    .Where(grant => grant.Permission.Scope == PermissionScope.Tenant)
                    .Select(grant => grant.Permission.Code)));
        }

        var list = await codes.ToListAsync(cancellationToken);
        return list.Distinct(StringComparer.Ordinal).OrderBy(code => code, StringComparer.Ordinal).ToList();
    }

    public async Task<List<string>> ListRoleNamesByUserIdAsync(
      Guid userId,
      Guid? tenantId,
      CancellationToken cancellationToken = default)
    {
        var names = await PlatformAssignments(userId)
            .OrderBy(assignment => assignment.RoleId)
            .Select(assignment => assignment.Role.Name)
            .ToListAsync(cancellationToken);
        if (tenantId is Guid tenant)
        {
            names.AddRange(await TenantAssignments(tenant)
                .Where(assignment => assignment.TenantUser.UserId == userId)
                .OrderBy(assignment => assignment.RoleId)
                .Select(assignment => assignment.Role.Name)
                .ToListAsync(cancellationToken));
        }

        return names;
    }

    public Task<List<int>> ListTenantRoleIdsAsync(Guid tenantUserId, CancellationToken cancellationToken = default) =>
        _context.TenantUserRole.Where(assignment => assignment.TenantUserId == tenantUserId)
            .OrderBy(assignment => assignment.RoleId)
            .Select(assignment => assignment.RoleId)
            .ToListAsync(cancellationToken);

    public async Task<bool> AddTenantRoleAsync(Guid tenantUserId, int roleId, CancellationToken cancellationToken = default)
    {
        if (await _context.TenantUserRole.AnyAsync(assignment =>
                assignment.TenantUserId == tenantUserId && assignment.RoleId == roleId, cancellationToken))
            return false;
        _context.TenantUserRole.Add(new TenantUserRoleEntity { TenantUserId = tenantUserId, RoleId = roleId });
        await _context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> RemoveTenantRoleAsync(Guid tenantUserId, int roleId, CancellationToken cancellationToken = default)
    {
        var rows = await _context.TenantUserRole.AsTracking()
            .Where(assignment => assignment.TenantUserId == tenantUserId && assignment.RoleId == roleId)
            .ToListAsync(cancellationToken);
        _context.TenantUserRole.RemoveRange(rows);
        await _context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    public async Task<int> RemoveTenantRolesAsync(Guid tenantUserId, CancellationToken cancellationToken = default)
    {
        var rows = await _context.TenantUserRole.AsTracking()
            .Where(assignment => assignment.TenantUserId == tenantUserId)
            .ToListAsync(cancellationToken);
        _context.TenantUserRole.RemoveRange(rows);
        await _context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    public Task<List<string>> ListRolePermissionCodesAsync(int roleId, CancellationToken cancellationToken = default) =>
        _context.RolePermission.Where(grant => grant.RoleId == roleId)
            .Select(grant => grant.Permission.Code)
            .ToListAsync(cancellationToken);

    private IQueryable<UserRoleEntity> PlatformAssignments(Guid userId) =>
        _context.UserRole.Where(assignment => assignment.UserId == userId && assignment.Role.IsActive &&
            assignment.Role.Scope == PermissionScope.Platform);

    // Active roles of active members of the tenant: built-in roles and the tenant's own.
    private IQueryable<TenantUserRoleEntity> TenantAssignments(Guid tenantId) =>
        _context.TenantUserRole.Where(assignment => assignment.TenantUser.TenantId == tenantId &&
            assignment.TenantUser.Status == TenantUserStatus.Active &&
            assignment.Role.IsActive && assignment.Role.Scope == PermissionScope.Tenant &&
            (assignment.Role.TenantId == null || assignment.Role.TenantId == tenantId));

    public async Task<List<UserRoleEntity>> ListByUserIdRawSqlAsync(
      Guid userId,
      CancellationToken cancellationToken = default)
    {
        return await _context.UserRole
          .FromSql($"""
        SELECT "UserId", "RoleId", "Metadata"
        FROM "UserRoles"
        WHERE "UserId" = {userId}
        ORDER BY "RoleId"
        """)
          .AsNoTracking()
          .ToListAsync(cancellationToken);
    }

    public async Task<int> InsertRawSqlAsync(
      UserRoleEntity userRole,
      CancellationToken cancellationToken = default)
    {
        return await _context.Database.ExecuteSqlAsync($"""
      INSERT INTO "UserRoles" ("UserId", "RoleId", "Metadata")
      VALUES ({userRole.UserId}, {userRole.RoleId}, {userRole.Metadata})
      ON CONFLICT ("UserId", "RoleId") DO NOTHING
      """, cancellationToken);
    }

    public async Task<int> UpdateMetadataRawSqlAsync(
      Guid userId,
      int roleId,
      JsonDocument? metadata,
      CancellationToken cancellationToken = default)
    {
        return await _context.Database.ExecuteSqlAsync($"""
      UPDATE "UserRoles"
      SET "Metadata" = {metadata}
      WHERE "UserId" = {userId} AND "RoleId" = {roleId}
      """, cancellationToken);
    }

    public async Task<int> DeleteRawSqlAsync(
      Guid userId,
      int roleId,
      CancellationToken cancellationToken = default)
    {
        return await _context.Database.ExecuteSqlAsync($"""
      DELETE FROM "UserRoles"
      WHERE "UserId" = {userId} AND "RoleId" = {roleId}
      """, cancellationToken);
    }
}