using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentMemberRepository(CoreDbContext context) : IAgentMemberRepository
{
    private DbSet<AgentMemberEntity> Members => context.Set<AgentMemberEntity>();
    private DbSet<AgentDepartmentGrantEntity> DepartmentGrants => context.Set<AgentDepartmentGrantEntity>();
    private DbSet<DepartmentMemberEntity> DepartmentMembers => context.Set<DepartmentMemberEntity>();

    public Task<AgentAccessSubject?> GetAccessSubjectAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        context.Set<AgentEntity>().AsNoTracking()
            .Where(agent => agent.TenantId == tenantId && agent.Id == agentId)
            .Select(agent => new AgentAccessSubject(agent.Id, agent.Visibility, agent.CreatedByUserId))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<AgentPermission> GetPermissionsAsync(
        Guid tenantId, Guid agentId, Guid userId, CancellationToken cancellationToken)
    {
        var own = await Members.AsNoTracking()
            .Where(member => member.TenantId == tenantId && member.AgentId == agentId && member.UserId == userId)
            .Select(member => member.Permissions)
            .ToListAsync(cancellationToken);
        var viaDepartments = await DepartmentGrants.AsNoTracking()
            .Where(grant => grant.TenantId == tenantId && grant.AgentId == agentId &&
                DepartmentMembers.Any(member => member.TenantId == tenantId && member.DepartmentId == grant.DepartmentId && member.UserId == userId))
            .Select(grant => grant.Permissions)
            .ToListAsync(cancellationToken);
        return own.Concat(viaDepartments).Aggregate(AgentPermission.None, (all, permissions) => all | permissions);
    }

    public Task<AgentMemberEntity?> GetAsync(Guid tenantId, Guid agentId, Guid userId, CancellationToken cancellationToken) =>
        Members.AsTracking().SingleOrDefaultAsync(member =>
            member.TenantId == tenantId && member.AgentId == agentId && member.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<AgentMemberReadModel>> ListAsync(
        Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        await (from member in Members.AsNoTracking()
               join user in context.User.AsNoTracking() on member.UserId equals user.Id
               where member.TenantId == tenantId && member.AgentId == agentId
               orderby member.Permissions descending, user.Email
               select new AgentMemberReadModel(
                   member.UserId, user.Email, user.FullName, member.Permissions, member.InvitedByUserId, member.CreatedAt))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentMemberCandidateReadModel>> ListCandidatesAsync(
        Guid tenantId,
        Guid agentId,
        Guid? creatorUserId,
        string? searchTerm,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = context.TenantUser.AsNoTracking().Where(tenantUser =>
            tenantUser.TenantId == tenantId &&
            tenantUser.Status == TenantUserStatus.Active &&
            tenantUser.User.IsActive &&
            tenantUser.UserId != creatorUserId &&
            !Members.Any(member => member.AgentId == agentId && member.UserId == tenantUser.UserId));
        var normalizedSearch = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalizedSearch))
        {
            query = query.Where(tenantUser =>
                tenantUser.User.Email.ToUpper().Contains(normalizedSearch) ||
                (tenantUser.User.FirstName != null && tenantUser.User.FirstName.ToUpper().Contains(normalizedSearch)) ||
                (tenantUser.User.LastName != null && tenantUser.User.LastName.ToUpper().Contains(normalizedSearch)));
        }

        return await query
            .OrderBy(tenantUser => tenantUser.User.Email)
            .Take(limit)
            .Select(tenantUser => new AgentMemberCandidateReadModel(
                tenantUser.UserId, tenantUser.User.Email, tenantUser.User.FullName))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, AgentPermission>> GetPermissionsForUserAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var permissions = await Members.AsNoTracking()
            .Where(member => member.TenantId == tenantId && member.UserId == userId)
            .ToDictionaryAsync(member => member.AgentId, member => member.Permissions, cancellationToken);
        var viaDepartments = await DepartmentGrants.AsNoTracking()
            .Where(grant => grant.TenantId == tenantId &&
                DepartmentMembers.Any(member => member.TenantId == tenantId && member.DepartmentId == grant.DepartmentId && member.UserId == userId))
            .Select(grant => new { grant.AgentId, grant.Permissions })
            .ToListAsync(cancellationToken);
        foreach (var grant in viaDepartments)
            permissions[grant.AgentId] = permissions.GetValueOrDefault(grant.AgentId) | grant.Permissions;
        return permissions;
    }

    public async Task<IReadOnlyList<AgentDepartmentGrantReadModel>> ListDepartmentGrantsAsync(
        Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        await (from grant in DepartmentGrants.AsNoTracking()
               join department in context.Set<DepartmentEntity>().AsNoTracking() on grant.DepartmentId equals department.Id
               where grant.TenantId == tenantId && grant.AgentId == agentId && department.TenantId == tenantId
               orderby grant.Permissions descending, department.Name
               select new AgentDepartmentGrantReadModel(grant.DepartmentId, department.Name,
                   DepartmentMembers.Count(member => member.TenantId == tenantId && member.DepartmentId == department.Id),
                   grant.Permissions, grant.CreatedAt))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentDepartmentCandidateReadModel>> ListDepartmentCandidatesAsync(
        Guid tenantId, Guid agentId, string? searchTerm, int limit, CancellationToken cancellationToken)
    {
        var query = context.Set<DepartmentEntity>().AsNoTracking().Where(department => department.TenantId == tenantId &&
            !DepartmentGrants.Any(grant => grant.TenantId == tenantId && grant.AgentId == agentId && grant.DepartmentId == department.Id));
        var normalized = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalized)) query = query.Where(department => department.Name.ToUpper().Contains(normalized));
        return await query.OrderBy(department => department.Name).Take(limit)
            .Select(department => new AgentDepartmentCandidateReadModel(department.Id, department.Name,
                DepartmentMembers.Count(member => member.TenantId == tenantId && member.DepartmentId == department.Id)))
            .ToListAsync(cancellationToken);
    }

    public Task<AgentDepartmentCandidateReadModel?> GetDepartmentAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken) =>
        context.Set<DepartmentEntity>().AsNoTracking()
            .Where(department => department.TenantId == tenantId && department.Id == departmentId)
            .Select(department => new AgentDepartmentCandidateReadModel(department.Id, department.Name,
                DepartmentMembers.Count(member => member.TenantId == tenantId && member.DepartmentId == department.Id)))
            .SingleOrDefaultAsync(cancellationToken);

    public Task<AgentDepartmentGrantEntity?> GetDepartmentGrantAsync(Guid tenantId, Guid agentId, Guid departmentId,
        CancellationToken cancellationToken) =>
        DepartmentGrants.AsTracking().SingleOrDefaultAsync(grant =>
            grant.TenantId == tenantId && grant.AgentId == agentId && grant.DepartmentId == departmentId, cancellationToken);

    public void AddDepartmentGrant(AgentDepartmentGrantEntity grant) => DepartmentGrants.Add(grant);

    public void RemoveDepartmentGrant(AgentDepartmentGrantEntity grant) => DepartmentGrants.Remove(grant);

    public Task<AgentMemberCandidateReadModel?> GetUserAsync(Guid userId, CancellationToken cancellationToken) =>
        context.User.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => new AgentMemberCandidateReadModel(user.Id, user.Email, user.FullName))
            .SingleOrDefaultAsync(cancellationToken);

    public void Add(AgentMemberEntity member) => Members.Add(member);

    public void Remove(AgentMemberEntity member) => Members.Remove(member);

    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            return false;
        }
    }
}
