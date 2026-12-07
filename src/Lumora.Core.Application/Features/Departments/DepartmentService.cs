using Lumora.Core.Application.Services;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Departments;

public interface IDepartmentService
{
    Task<IReadOnlyList<DepartmentResponse>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<DepartmentResponse>> CreateAsync(Guid tenantId, SaveDepartmentRequest request, CancellationToken cancellationToken);
    Task<Result<DepartmentResponse>> UpdateAsync(Guid tenantId, Guid id, SaveDepartmentRequest request,
        CancellationToken cancellationToken);
    Task<Result> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<Result<PagedResult<DepartmentMemberResponse>>> ListMembersAsync(Guid tenantId, Guid id,
        DepartmentMembersQuery query, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<DepartmentMemberCandidateResponse>>> ListCandidatesAsync(Guid tenantId, Guid id,
        string? search, bool includeAssigned, CancellationToken cancellationToken);
    /// <summary>Moves a member of one department to another department of the tenant.</summary>
    Task<Result> TransferMemberAsync(Guid tenantId, Guid fromId, Guid userId, TransferDepartmentMemberRequest request,
        CancellationToken cancellationToken);
    Task<Result<AddDepartmentMembersResponse>> AddMembersAsync(Guid tenantId, Guid id, AddDepartmentMembersRequest request,
        CancellationToken cancellationToken);
    Task<Result> RemoveMemberAsync(Guid tenantId, Guid id, Guid userId, CancellationToken cancellationToken);
    /// <summary>
    /// Each user's departments as paths from the top level, joined with dots ("Sales.North"), sorted; users without
    /// a department are left out.
    /// </summary>
    Task<Result<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>> GetUserPathsAsync(Guid tenantId,
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
}

/// <summary>
/// A tenant's departments (nested, names unique among siblings) and who belongs to them. A department opens what is
/// shared with it (agents, ontology packs, support requests), so since 2026-12-06 nobody adds themselves unless they are
/// an Owner, and nobody adds, moves or removes a person holding permissions they lack (<see cref="IAuthorityGuard"/>).
/// Every committed change is written to the tenant's audit log (2026-12-07).
/// </summary>
public sealed class DepartmentService(IDepartmentRepository departments, IUnitOfWork unitOfWork, ICurrentUser currentUser,
    IAuthorityGuard? authority = null, IAdminActionAuditor? auditor = null)
    : IDepartmentService
{
    public const int MaxMembersPerRequest = 100;
    public const int CandidateLimit = 20;
    public const int MaxSearchLength = 100;

    public async Task<IReadOnlyList<DepartmentResponse>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var all = await departments.ListAsync(tenantId, cancellationToken);
        var counts = await departments.CountMembersAsync(tenantId, cancellationToken);
        return all.Select(department => Map(department, counts.GetValueOrDefault(department.Id))).ToArray();
    }

    public async Task<Result<DepartmentResponse>> CreateAsync(Guid tenantId, SaveDepartmentRequest request,
        CancellationToken cancellationToken)
    {
        var all = await departments.ListAsync(tenantId, cancellationToken);
        if (Check(all, null, request) is { } error) return Result<DepartmentResponse>.Failure(error);
        var now = DateTime.UtcNow;
        var department = new DepartmentEntity
        {
            TenantId = tenantId,
            ParentId = request.ParentId,
            Name = request.Name!.Trim(),
            Description = NullIfEmpty(request.Description),
            CreatedAt = now,
            UpdatedAt = now
        };
        await departments.AddAsync(department, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync(AuditActions.DepartmentCreated, AuditEntityTypes.Department, department.Id,
            new { name = department.Name, parentId = department.ParentId }, cancellationToken);
        return Result<DepartmentResponse>.Success(Map(department, 0));
    }

    public async Task<Result<DepartmentResponse>> UpdateAsync(Guid tenantId, Guid id, SaveDepartmentRequest request,
        CancellationToken cancellationToken)
    {
        var all = await departments.ListAsync(tenantId, cancellationToken);
        var department = all.SingleOrDefault(item => item.Id == id);
        if (department is null) return Result<DepartmentResponse>.Failure(DepartmentErrors.NotFound);
        if (Check(all, department, request) is { } error) return Result<DepartmentResponse>.Failure(error);
        var before = new { name = department.Name, description = department.Description, parentId = department.ParentId };
        department.Name = request.Name!.Trim();
        department.Description = NullIfEmpty(request.Description);
        department.ParentId = request.ParentId;
        department.UpdatedAt = DateTime.UtcNow;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync(AuditActions.DepartmentUpdated, AuditEntityTypes.Department, id, new
        {
            name = department.Name,
            before,
            after = new { name = department.Name, description = department.Description, parentId = department.ParentId }
        }, cancellationToken);
        var counts = await departments.CountMembersAsync(tenantId, cancellationToken);
        return Result<DepartmentResponse>.Success(Map(department, counts.GetValueOrDefault(id)));
    }

    public async Task<Result> DeleteAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        var all = await departments.ListAsync(tenantId, cancellationToken);
        var department = all.SingleOrDefault(item => item.Id == id);
        if (department is null) return Result.Failure(DepartmentErrors.NotFound);
        if (all.Any(item => item.ParentId == id)) return Result.Failure(DepartmentErrors.HasChildren);
        await departments.RemoveAsync(department, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync(AuditActions.DepartmentDeleted, AuditEntityTypes.Department, id,
            new { name = department.Name, parentId = department.ParentId }, cancellationToken);
        return Result.Success();
    }

    public async Task<Result<PagedResult<DepartmentMemberResponse>>> ListMembersAsync(Guid tenantId, Guid id,
        DepartmentMembersQuery query, CancellationToken cancellationToken)
    {
        if (query.SearchTerm is { Length: > MaxSearchLength })
            return Result<PagedResult<DepartmentMemberResponse>>.Failure(DepartmentErrors.InvalidQuery);
        if (!await ExistsAsync(tenantId, id, cancellationToken))
            return Result<PagedResult<DepartmentMemberResponse>>.Failure(DepartmentErrors.NotFound);
        var page = Math.Max(query.Page ?? 1, 1);
        var pageSize = Math.Clamp(query.PageSize ?? 10, 1, 100);
        var (rows, total) = await departments.ListMembersAsync(tenantId, id, query.SearchTerm, page, pageSize, cancellationToken);
        return Result<PagedResult<DepartmentMemberResponse>>.Success(new(
            rows.Select(row => new DepartmentMemberResponse(row.UserId, row.Email, row.FirstName, row.LastName,
                BrandingImages.UserAvatarUrl(row.UserId, row.AvatarBlobName), row.AddedAt)).ToArray(),
            page, (int)Math.Ceiling((double)total / pageSize), pageSize, total));
    }

    public async Task<Result<IReadOnlyList<DepartmentMemberCandidateResponse>>> ListCandidatesAsync(Guid tenantId, Guid id,
        string? search, bool includeAssigned, CancellationToken cancellationToken)
    {
        if (search is { Length: > MaxSearchLength })
            return Result<IReadOnlyList<DepartmentMemberCandidateResponse>>.Failure(DepartmentErrors.InvalidQuery);
        var all = await departments.ListAsync(tenantId, cancellationToken);
        if (all.All(item => item.Id != id))
            return Result<IReadOnlyList<DepartmentMemberCandidateResponse>>.Failure(DepartmentErrors.NotFound);
        var byId = all.ToDictionary(item => item.Id);
        var rows = await departments.ListCandidatesAsync(tenantId, id, search, includeAssigned, CandidateLimit, cancellationToken);
        return Result<IReadOnlyList<DepartmentMemberCandidateResponse>>.Success(rows.Select(row =>
            new DepartmentMemberCandidateResponse(row.UserId, row.Email, row.FirstName, row.LastName,
                BrandingImages.UserAvatarUrl(row.UserId, row.AvatarBlobName),
                row.CurrentDepartmentId is Guid current ? PathOf(byId, current) : null)).ToArray());
    }

    public Task<Result<AddDepartmentMembersResponse>> AddMembersAsync(Guid tenantId, Guid id,
        AddDepartmentMembersRequest request, CancellationToken cancellationToken) =>
        AddMembersAsync(tenantId, id, request, transfer: false, cancellationToken);

    // A transfer is one person moved, so it is audited as a move rather than as an add.
    private async Task<Result<AddDepartmentMembersResponse>> AddMembersAsync(Guid tenantId, Guid id,
        AddDepartmentMembersRequest request, bool transfer, CancellationToken cancellationToken)
    {
        var userIds = request.UserIds?.Distinct().ToArray() ?? [];
        if (userIds.Length is 0 or > MaxMembersPerRequest)
            return Result<AddDepartmentMembersResponse>.Failure(DepartmentErrors.InvalidMembers);
        var department = await FindAsync(tenantId, id, cancellationToken);
        if (department is null)
            return Result<AddDepartmentMembersResponse>.Failure(DepartmentErrors.NotFound);
        if (await MembershipAuthorityErrorAsync(tenantId, userIds, joining: true, cancellationToken) is { } denied)
            return Result<AddDepartmentMembersResponse>.Failure(denied);
        var active = await departments.ActiveTenantMembersAsync(tenantId, userIds, cancellationToken);
        if (active.Count != userIds.Length)
            return Result<AddDepartmentMembersResponse>.Failure(DepartmentErrors.InvalidMembers);
        var current = await departments.CurrentDepartmentsAsync(tenantId, userIds, cancellationToken);
        var already = userIds.Where(userId => current.TryGetValue(userId, out var department) && department == id).ToArray();
        var elsewhere = userIds.Where(userId => current.TryGetValue(userId, out var department) && department != id).ToArray();
        if (elsewhere.Length > 0 && !request.MoveFromOtherDepartments)
            return Result<AddDepartmentMembersResponse>.Failure(DepartmentErrors.InAnotherDepartment);
        var movedFrom = elsewhere.ToDictionary(userId => userId, userId => current[userId]);
        if (elsewhere.Length > 0) await departments.RemoveMembershipsAsync(tenantId, elsewhere, cancellationToken);
        var now = DateTime.UtcNow;
        var added = userIds.Where(userId => !already.Contains(userId)).Select(userId => new DepartmentMemberEntity
        {
            DepartmentId = id,
            UserId = userId,
            TenantId = tenantId,
            AddedAt = now,
            AddedByUserId = currentUser.UserId
        }).ToArray();
        await departments.AddMembersAsync(added, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (transfer)
        {
            foreach (var (userId, fromId) in movedFrom)
                await AuditAsync(AuditActions.DepartmentMemberMoved, AuditEntityTypes.DepartmentMember, id,
                    new { name = department.Name, userId, fromDepartmentId = fromId, toDepartmentId = id }, cancellationToken);
        }
        else if (added.Length > 0)
        {
            await AuditAsync(AuditActions.DepartmentMemberAdded, AuditEntityTypes.DepartmentMember, id, new
            {
                name = department.Name,
                departmentId = id,
                userIds = added.Select(member => member.UserId).ToArray(),
                movedFrom = movedFrom.Select(pair => new { userId = pair.Key, departmentId = pair.Value }).ToArray()
            }, cancellationToken);
        }
        return Result<AddDepartmentMembersResponse>.Success(new(added.Length - elsewhere.Length, already.Length, elsewhere.Length));
    }

    public async Task<Result> TransferMemberAsync(Guid tenantId, Guid fromId, Guid userId, TransferDepartmentMemberRequest request,
        CancellationToken cancellationToken)
    {
        if (request.DepartmentId is not Guid toId) return Result.Failure(DepartmentErrors.NotFound);
        if (toId == fromId) return Result.Failure(DepartmentErrors.SameDepartment);
        var current = await departments.CurrentDepartmentsAsync(tenantId, [userId], cancellationToken);
        if (!current.TryGetValue(userId, out var department) || department != fromId) return Result.Failure(DepartmentErrors.MemberNotFound);
        var result = await AddMembersAsync(tenantId, toId, new([userId], MoveFromOtherDepartments: true), transfer: true,
            cancellationToken);
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error!);
    }

    public async Task<Result> RemoveMemberAsync(Guid tenantId, Guid id, Guid userId, CancellationToken cancellationToken)
    {
        var department = await FindAsync(tenantId, id, cancellationToken);
        if (department is null) return Result.Failure(DepartmentErrors.NotFound);
        if (await MembershipAuthorityErrorAsync(tenantId, [userId], joining: false, cancellationToken) is { } denied)
            return Result.Failure(denied);
        if (!await departments.RemoveMemberAsync(id, userId, cancellationToken)) return Result.Failure(DepartmentErrors.MemberNotFound);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await AuditAsync(AuditActions.DepartmentMemberRemoved, AuditEntityTypes.DepartmentMember, id,
            new { name = department.Name, departmentId = id, userId }, cancellationToken);
        return Result.Success();
    }

    public const int MaxUsersPerPathRequest = 200;
    public const char PathSeparator = '.';

    public async Task<Result<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>> GetUserPathsAsync(Guid tenantId,
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (userIds.Count > MaxUsersPerPathRequest)
            return Result<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>.Failure(DepartmentErrors.TooManyUsers);
        if (userIds.Count == 0)
            return Result<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>.Success(new Dictionary<Guid, IReadOnlyList<string>>());
        var memberships = await departments.ListMembershipsAsync(tenantId, userIds.Distinct().ToArray(), cancellationToken);
        if (memberships.Count == 0)
            return Result<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>.Success(new Dictionary<Guid, IReadOnlyList<string>>());
        var byId = (await departments.ListAsync(tenantId, cancellationToken)).ToDictionary(item => item.Id);
        var paths = memberships.GroupBy(membership => membership.UserId).ToDictionary(group => group.Key,
            group => (IReadOnlyList<string>)group.Select(membership => PathOf(byId, membership.DepartmentId))
                .Where(path => path.Length > 0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray());
        return Result<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>.Success(paths);
    }

    // Names from the top level down to the department; a broken parent link simply ends the path.
    internal static string PathOf(IReadOnlyDictionary<Guid, DepartmentEntity> byId, Guid departmentId)
    {
        var names = new List<string>();
        var seen = new HashSet<Guid>();
        for (Guid? cursor = departmentId; cursor is Guid id && byId.TryGetValue(id, out var department) && seen.Add(id); cursor = department.ParentId)
            names.Add(department.Name);
        names.Reverse();
        return string.Join(PathSeparator, names);
    }

    // Name 1-120 characters and unique among siblings (ignoring case); the parent exists in the tenant and is not
    // the department itself or one of its descendants.
    internal static AppError? Check(IReadOnlyList<DepartmentEntity> all, DepartmentEntity? current, SaveDepartmentRequest request)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > DepartmentEntity.MaxNameLength) return DepartmentErrors.InvalidName;
        if (request.Description is { Length: > DepartmentEntity.MaxDescriptionLength }) return DepartmentErrors.DescriptionTooLong;
        if (request.ParentId is Guid parentId)
        {
            if (all.All(item => item.Id != parentId)) return DepartmentErrors.ParentNotFound;
            if (current is not null)
            {
                for (Guid? cursor = parentId; cursor is Guid step; cursor = all.Single(item => item.Id == step).ParentId)
                    if (step == current.Id) return DepartmentErrors.Cycle;
            }
        }
        if (all.Any(item => item.Id != current?.Id && item.ParentId == request.ParentId &&
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            return DepartmentErrors.DuplicateName;
        return null;
    }

    // Adding yourself needs Owner; anyone else must not hold permissions the caller lacks. Leaving is always allowed.
    private async Task<AppError?> MembershipAuthorityErrorAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, bool joining,
        CancellationToken cancellationToken)
    {
        if (authority is null) return null;
        foreach (var userId in userIds)
        {
            if (userId == currentUser.UserId)
            {
                if (joining && !await authority.HoldsRoleAsync(Domain.Constants.DefaultRoles.OwnerId, cancellationToken))
                    return DepartmentErrors.SelfJoin;
            }
            else if (!await authority.CoversUserAsync(userId, tenantId, cancellationToken))
            {
                return RoleErrors.HigherAuthority;
            }
        }
        return null;
    }

    private Task AuditAsync(string action, string entityType, Guid entityId, object metadata, CancellationToken cancellationToken) =>
        auditor is { CanAudit: true } ? auditor.RecordAsync(action, entityType, entityId, metadata, cancellationToken) : Task.CompletedTask;

    private async Task<bool> ExistsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        await FindAsync(tenantId, id, cancellationToken) is not null;

    private async Task<DepartmentEntity?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        (await departments.ListAsync(tenantId, cancellationToken)).SingleOrDefault(item => item.Id == id);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static DepartmentResponse Map(DepartmentEntity department, int memberCount) => new(department.Id,
        department.ParentId, department.Name, department.Description, memberCount, department.CreatedAt, department.UpdatedAt);
}
