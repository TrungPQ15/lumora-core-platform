using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class DepartmentRepository(CoreDbContext context) : IDepartmentRepository
{
    private DbSet<DepartmentEntity> Departments => context.Set<DepartmentEntity>();
    private DbSet<DepartmentMemberEntity> Members => context.Set<DepartmentMemberEntity>();

    public Task<List<DepartmentEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Departments.AsTracking().Where(department => department.TenantId == tenantId)
            .OrderBy(department => department.Name).ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, int>> CountMembersAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await Members.AsNoTracking().Where(member => member.TenantId == tenantId)
            .GroupBy(member => member.DepartmentId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);

    public async Task AddAsync(DepartmentEntity department, CancellationToken cancellationToken) =>
        await Departments.AddAsync(department, cancellationToken);

    public async Task RemoveAsync(DepartmentEntity department, CancellationToken cancellationToken)
    {
        Members.RemoveRange(await Members.AsTracking().Where(member => member.DepartmentId == department.Id)
            .ToListAsync(cancellationToken));
        Departments.Remove(department);
    }

    public async Task<(IReadOnlyList<DepartmentMemberRow> Rows, int Total)> ListMembersAsync(Guid tenantId,
        Guid departmentId, string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = Members.AsNoTracking()
            .Where(member => member.TenantId == tenantId && member.DepartmentId == departmentId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(member => member.User.Email.ToUpper().Contains(term) ||
                (member.User.FirstName != null && member.User.FirstName.ToUpper().Contains(term)) ||
                (member.User.LastName != null && member.User.LastName.ToUpper().Contains(term)));
        }
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(member => member.User.FirstName).ThenBy(member => member.User.Email)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(member => new DepartmentMemberRow(member.UserId, member.User.Email, member.User.FirstName,
                member.User.LastName, member.User.AvatarBlobName, member.AddedAt))
            .ToListAsync(cancellationToken);
        return (rows, total);
    }

    public async Task<IReadOnlyList<DepartmentCandidateRow>> ListCandidatesAsync(Guid tenantId, Guid departmentId,
        string? search, bool includeAssigned, int limit, CancellationToken cancellationToken)
    {
        var links = context.TenantUser.AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.Status == TenantUserStatus.Active)
            .Where(link => !Members.Any(member => member.DepartmentId == departmentId && member.UserId == link.UserId));
        if (!includeAssigned)
            links = links.Where(link => !Members.Any(member => member.TenantId == tenantId && member.UserId == link.UserId));
        var query = links.Join(context.User.AsNoTracking(), link => link.UserId, user => user.Id, (_, user) => user);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(user => user.Email.ToUpper().Contains(term) ||
                (user.FirstName != null && user.FirstName.ToUpper().Contains(term)) ||
                (user.LastName != null && user.LastName.ToUpper().Contains(term)));
        }
        return await query.OrderBy(user => user.FirstName).ThenBy(user => user.Email).Take(limit)
            .Select(user => new DepartmentCandidateRow(user.Id, user.Email, user.FirstName, user.LastName, user.AvatarBlobName,
                Members.Where(member => member.TenantId == tenantId && member.UserId == user.Id)
                    .Select(member => (Guid?)member.DepartmentId).FirstOrDefault()))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlySet<Guid>> ActiveTenantMembersAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken) =>
        (await context.TenantUser.AsNoTracking()
            .Where(link => link.TenantId == tenantId && link.Status == TenantUserStatus.Active && userIds.Contains(link.UserId))
            .Select(link => link.UserId).ToListAsync(cancellationToken)).ToHashSet();

    public async Task<IReadOnlyDictionary<Guid, Guid>> CurrentDepartmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken) =>
        (await Members.AsNoTracking().Where(member => member.TenantId == tenantId && userIds.Contains(member.UserId))
            .Select(member => new { member.UserId, member.DepartmentId }).ToListAsync(cancellationToken))
        .GroupBy(member => member.UserId).ToDictionary(group => group.Key, group => group.First().DepartmentId);

    public async Task RemoveMembershipsAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        Members.RemoveRange(await Members.AsTracking().Where(member => member.TenantId == tenantId && userIds.Contains(member.UserId))
            .ToListAsync(cancellationToken));

    public async Task AddMembersAsync(IEnumerable<DepartmentMemberEntity> members, CancellationToken cancellationToken) =>
        await Members.AddRangeAsync(members, cancellationToken);

    public async Task<IReadOnlyList<(Guid UserId, Guid DepartmentId)>> ListMembershipsAsync(Guid tenantId,
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
        (await Members.AsNoTracking().Where(member => member.TenantId == tenantId && userIds.Contains(member.UserId))
            .Select(member => new { member.UserId, member.DepartmentId }).ToListAsync(cancellationToken))
        .Select(member => (member.UserId, member.DepartmentId)).ToArray();

    public async Task<bool> RemoveMemberAsync(Guid departmentId, Guid userId, CancellationToken cancellationToken)
    {
        var member = await Members.AsTracking()
            .SingleOrDefaultAsync(item => item.DepartmentId == departmentId && item.UserId == userId, cancellationToken);
        if (member is null) return false;
        Members.Remove(member);
        return true;
    }
}
