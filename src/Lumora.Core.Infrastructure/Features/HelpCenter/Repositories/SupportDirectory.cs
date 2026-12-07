using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class SupportDirectory(CoreDbContext context) : ISupportDirectory
{
    private IQueryable<UserEntity> ActiveMembers(Guid tenantId) =>
        context.User.AsNoTracking().Where(user => context.TenantUser.Any(member =>
            member.TenantId == tenantId && member.UserId == user.Id && member.Status == TenantUserStatus.Active));

    public async Task<IReadOnlyList<SupportPerson>> ListWithPermissionAsync(Guid tenantId, string permissionCode,
        CancellationToken cancellationToken) =>
        await ActiveMembers(tenantId)
            // Roles per tenant (2026-11-26): the person's active roles in this tenant.
            .Where(user => context.TenantUserRole.Any(assignment =>
                assignment.TenantUser.TenantId == tenantId && assignment.TenantUser.UserId == user.Id &&
                assignment.Role.IsActive && (assignment.Role.TenantId == null || assignment.Role.TenantId == tenantId) &&
                assignment.Role.RolePermissions.Any(grant => grant.Permission.Code == permissionCode)))
            .OrderBy(user => user.FullName ?? user.Email)
            .Select(user => new SupportPerson(user.Id, user.Email, user.FullName, user.AvatarBlobName))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SupportPerson>> ListDepartmentMembersAsync(Guid tenantId, Guid departmentId,
        CancellationToken cancellationToken) =>
        await ActiveMembers(tenantId)
            .Where(user => context.Set<DepartmentMemberEntity>().Any(member =>
                member.TenantId == tenantId && member.DepartmentId == departmentId && member.UserId == user.Id))
            .OrderBy(user => user.FullName ?? user.Email)
            .Select(user => new SupportPerson(user.Id, user.Email, user.FullName, user.AvatarBlobName))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<SupportDepartment>> ListDepartmentsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.Set<DepartmentEntity>().AsNoTracking().Where(department => department.TenantId == tenantId)
            .OrderBy(department => department.Name)
            .Select(department => new SupportDepartment(department.Id, department.Name))
            .ToListAsync(cancellationToken);

    public Task<Guid?> DepartmentOfAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        context.Set<DepartmentMemberEntity>().AsNoTracking()
            .Where(member => member.TenantId == tenantId && member.UserId == userId)
            .Select(member => (Guid?)member.DepartmentId)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<SupportRoutingRuleEntity>> ListRulesAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.Set<SupportRoutingRuleEntity>().AsNoTracking().Where(rule => rule.TenantId == tenantId)
            .OrderBy(rule => rule.Category).ToListAsync(cancellationToken);

    public async Task ReplaceRulesAsync(Guid tenantId, IReadOnlyList<SupportRoutingRuleEntity> rules, CancellationToken cancellationToken)
    {
        var current = await context.Set<SupportRoutingRuleEntity>().AsTracking().Where(rule => rule.TenantId == tenantId)
            .ToListAsync(cancellationToken);
        context.RemoveRange(current);
        await context.AddRangeAsync(rules, cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
