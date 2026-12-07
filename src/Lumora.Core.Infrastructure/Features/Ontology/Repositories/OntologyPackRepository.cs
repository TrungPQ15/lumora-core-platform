using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class OntologyPackRepository(CoreDbContext context) : IOntologyPackRepository
{
    public async Task<IReadOnlyList<OntologyPackEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.OntologyPack.AsNoTracking()
            .Include(pack => pack.Versions)
            .AsSplitQuery()
            .Where(pack => pack.TenantId == tenantId)
            .OrderByDescending(pack => pack.UpdatedAt)
            .ToListAsync(cancellationToken);

    public Task<OntologyPackEntity?> GetAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        context.OntologyPack.AsTracking()
            .Include(pack => pack.Versions)
            .AsSplitQuery()
            .SingleOrDefaultAsync(pack => pack.TenantId == tenantId && pack.Id == packId, cancellationToken);

    public async Task<IReadOnlyList<(Guid Id, string Name)>> ListAgentsUsingAsync(Guid tenantId, Guid packId,
        CancellationToken cancellationToken)
    {
        var rows = await context.Agent.AsNoTracking()
            .Where(agent => agent.TenantId == tenantId && agent.Status != AgentStatus.Archived &&
                agent.Ontologies.Any(item => item.PackId == packId))
            .OrderBy(agent => agent.Name)
            .Select(agent => new { agent.Id, agent.Name })
            .Take(200)
            .ToListAsync(cancellationToken);
        return rows.Select(row => (row.Id, row.Name)).ToArray();
    }

    public Task<OntologyPackEntity?> GetByApiNameAsync(Guid tenantId, string apiName, CancellationToken cancellationToken) =>
        context.OntologyPack.AsTracking()
            .Include(pack => pack.Versions)
            .SingleOrDefaultAsync(pack => pack.TenantId == tenantId && pack.ApiName == apiName, cancellationToken);

    public Task<OntologyPackVersionEntity?> GetVersionAsync(
        Guid tenantId, Guid packId, Guid versionId, bool includeDefinitions, CancellationToken cancellationToken)
    {
        var query = context.OntologyPackVersion.AsTracking().Include(version => version.Pack).AsQueryable();
        if (includeDefinitions) query = query.Include(version => version.Definitions);
        return query.SingleOrDefaultAsync(version =>
            version.TenantId == tenantId && version.PackId == packId && version.Id == versionId, cancellationToken);
    }

    public Task<OntologyPackVersionEntity?> GetLatestPublishedAsync(
        Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        context.OntologyPackVersion.AsNoTracking()
            .Include(version => version.Pack)
            .Include(version => version.Definitions)
            .Where(version => version.TenantId == tenantId && version.PackId == packId &&
                version.Status == OntologyPackVersionStatus.Published)
            .OrderByDescending(version => version.Number)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<OntologyPublishedVersionStamp?> GetPublishedStampAsync(
        Guid tenantId, Guid packId, Guid? versionId, CancellationToken cancellationToken) =>
        context.OntologyPackVersion.AsNoTracking()
            .Where(version => version.TenantId == tenantId && version.PackId == packId &&
                version.Status == OntologyPackVersionStatus.Published && (versionId == null || version.Id == versionId))
            .OrderByDescending(version => version.Number)
            .Select(version => new OntologyPublishedVersionStamp(version.Id, version.Number, version.PackId,
                version.Pack.UpdatedAt))
            .FirstOrDefaultAsync(cancellationToken);

    public Task<OntologyPackVersionEntity?> GetPublishedVersionAsync(
        Guid tenantId, Guid versionId, CancellationToken cancellationToken) =>
        context.OntologyPackVersion.AsNoTracking()
            .Include(version => version.Pack)
            .Include(version => version.Definitions)
            .SingleOrDefaultAsync(version => version.TenantId == tenantId && version.Id == versionId &&
                version.Status == OntologyPackVersionStatus.Published, cancellationToken);

    public Task<int> CountDefinitionsAsync(Guid tenantId, Guid versionId, CancellationToken cancellationToken) =>
        context.OntologyDefinition.CountAsync(definition =>
            definition.TenantId == tenantId && definition.VersionId == versionId, cancellationToken);

    public void Add(OntologyPackEntity pack) => context.OntologyPack.Add(pack);

    public void AddVersion(OntologyPackVersionEntity version) => context.OntologyPackVersion.Add(version);

    public Task<OntologyPackShareEntity?> GetShareAsync(Guid tenantId, Guid packId, Guid userId, CancellationToken cancellationToken) =>
        context.OntologyPackShare.AsTracking()
            .SingleOrDefaultAsync(share => share.TenantId == tenantId && share.PackId == packId && share.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<OntologyPackShareReadModel>> ListSharesAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        await (from share in context.OntologyPackShare.AsNoTracking()
               join user in context.User.AsNoTracking() on share.UserId equals user.Id
               where share.TenantId == tenantId && share.PackId == packId
               orderby user.Email
               select new OntologyPackShareReadModel(share.UserId, user.Email, user.FullName, share.Permissions, share.UpdatedAt))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OntologyPackSharedPersonReadModel>> ListSharedPeopleAsync(Guid tenantId,
        IReadOnlyCollection<Guid> packIds, CancellationToken cancellationToken) =>
        packIds.Count == 0
            ? []
            : await (from share in context.OntologyPackShare.AsNoTracking()
                     join user in context.User.AsNoTracking() on share.UserId equals user.Id
                     where share.TenantId == tenantId && packIds.Contains(share.PackId)
                     orderby user.FullName ?? user.Email
                     select new OntologyPackSharedPersonReadModel(share.PackId, share.UserId, user.Email, user.FullName, user.AvatarBlobName))
                .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OntologyPackEntity>> ListSharedWithAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        await context.OntologyPack.AsNoTracking()
            .Include(pack => pack.Versions)
            .AsSplitQuery()
            .Where(pack => pack.TenantId == tenantId && (context.OntologyPackShare.Any(share =>
                share.TenantId == tenantId && share.PackId == pack.Id && share.UserId == userId) ||
                DepartmentSharesOf(tenantId, userId).Any(share => share.PackId == pack.Id)))
            .OrderByDescending(pack => pack.UpdatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OntologyPackUserReadModel>> ListShareCandidatesAsync(
        Guid tenantId, Guid packId, Guid ownerUserId, string? searchTerm, int limit, CancellationToken cancellationToken)
    {
        var query = context.TenantUser.AsNoTracking().Where(tenantUser =>
            tenantUser.TenantId == tenantId &&
            tenantUser.Status == TenantUserStatus.Active &&
            tenantUser.User.IsActive &&
            tenantUser.UserId != ownerUserId &&
            !context.OntologyPackShare.Any(share => share.TenantId == tenantId && share.PackId == packId && share.UserId == tenantUser.UserId));
        var normalized = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalized))
            query = query.Where(tenantUser =>
                tenantUser.User.Email.ToUpper().Contains(normalized) ||
                (tenantUser.User.FirstName != null && tenantUser.User.FirstName.ToUpper().Contains(normalized)) ||
                (tenantUser.User.LastName != null && tenantUser.User.LastName.ToUpper().Contains(normalized)));
        return await query.OrderBy(tenantUser => tenantUser.User.Email).Take(limit)
            .Select(tenantUser => new OntologyPackUserReadModel(tenantUser.UserId, tenantUser.User.Email, tenantUser.User.FullName))
            .ToListAsync(cancellationToken);
    }

    public Task<OntologyPackUserReadModel?> GetActiveMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        context.TenantUser.AsNoTracking()
            .Where(tenantUser => tenantUser.TenantId == tenantId && tenantUser.UserId == userId &&
                tenantUser.Status == TenantUserStatus.Active && tenantUser.User.IsActive)
            .Select(tenantUser => new OntologyPackUserReadModel(tenantUser.UserId, tenantUser.User.Email, tenantUser.User.FullName))
            .SingleOrDefaultAsync(cancellationToken);

    public void AddShare(OntologyPackShareEntity share) => context.OntologyPackShare.Add(share);

    // Department shares that reach the person: departments they are a direct member of.
    private IQueryable<OntologyPackDepartmentShareEntity> DepartmentSharesOf(Guid tenantId, Guid userId) =>
        context.OntologyPackDepartmentShare.Where(share => share.TenantId == tenantId &&
            context.Set<DepartmentMemberEntity>().Any(member =>
                member.TenantId == tenantId && member.DepartmentId == share.DepartmentId && member.UserId == userId));

    public async Task<OntologyPackPermission> GetDepartmentPermissionsAsync(Guid tenantId, Guid packId, Guid userId,
        CancellationToken cancellationToken) =>
        (await DepartmentSharesOf(tenantId, userId).AsNoTracking().Where(share => share.PackId == packId)
            .Select(share => share.Permissions).ToListAsync(cancellationToken))
        .Aggregate(OntologyPackPermission.None, (all, permissions) => all | permissions);

    public Task<OntologyPackDepartmentShareEntity?> GetDepartmentShareAsync(Guid tenantId, Guid packId, Guid departmentId,
        CancellationToken cancellationToken) =>
        context.OntologyPackDepartmentShare.AsTracking().SingleOrDefaultAsync(share =>
            share.TenantId == tenantId && share.PackId == packId && share.DepartmentId == departmentId, cancellationToken);

    public async Task<IReadOnlyList<OntologyPackDepartmentShareReadModel>> ListDepartmentSharesAsync(Guid tenantId,
        IReadOnlyCollection<Guid> packIds, CancellationToken cancellationToken) =>
        packIds.Count == 0
            ? []
            : await (from share in context.OntologyPackDepartmentShare.AsNoTracking()
                     join department in context.Set<DepartmentEntity>().AsNoTracking() on share.DepartmentId equals department.Id
                     where share.TenantId == tenantId && packIds.Contains(share.PackId) && department.TenantId == tenantId
                     orderby department.Name
                     select new OntologyPackDepartmentShareReadModel(share.PackId, share.DepartmentId, department.Name,
                         context.Set<DepartmentMemberEntity>().Count(member => member.TenantId == tenantId && member.DepartmentId == department.Id),
                         share.Permissions, share.UpdatedAt))
                .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OntologyPackDepartmentReadModel>> ListDepartmentCandidatesAsync(Guid tenantId, Guid packId,
        string? searchTerm, int limit, CancellationToken cancellationToken)
    {
        var query = context.Set<DepartmentEntity>().AsNoTracking().Where(department => department.TenantId == tenantId &&
            !context.OntologyPackDepartmentShare.Any(share => share.TenantId == tenantId && share.PackId == packId && share.DepartmentId == department.Id));
        var normalized = searchTerm?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(normalized)) query = query.Where(department => department.Name.ToUpper().Contains(normalized));
        return await query.OrderBy(department => department.Name).Take(limit)
            .Select(department => new OntologyPackDepartmentReadModel(department.Id, department.Name,
                context.Set<DepartmentMemberEntity>().Count(member => member.TenantId == tenantId && member.DepartmentId == department.Id)))
            .ToListAsync(cancellationToken);
    }

    public Task<OntologyPackDepartmentReadModel?> GetDepartmentAsync(Guid tenantId, Guid departmentId, CancellationToken cancellationToken) =>
        context.Set<DepartmentEntity>().AsNoTracking()
            .Where(department => department.TenantId == tenantId && department.Id == departmentId)
            .Select(department => new OntologyPackDepartmentReadModel(department.Id, department.Name,
                context.Set<DepartmentMemberEntity>().Count(member => member.TenantId == tenantId && member.DepartmentId == department.Id)))
            .SingleOrDefaultAsync(cancellationToken);

    public void AddDepartmentShare(OntologyPackDepartmentShareEntity share) => context.OntologyPackDepartmentShare.Add(share);

    public void RemoveDepartmentShare(OntologyPackDepartmentShareEntity share) => context.OntologyPackDepartmentShare.Remove(share);

    public void RemoveShare(OntologyPackShareEntity share) => context.OntologyPackShare.Remove(share);

    public void AddDefinition(OntologyDefinitionEntity definition) => context.OntologyDefinition.Add(definition);

    public void RemoveDefinition(OntologyDefinitionEntity definition) => context.OntologyDefinition.Remove(definition);

    public void RemoveVersion(OntologyPackVersionEntity version) => context.OntologyPackVersion.Remove(version);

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
