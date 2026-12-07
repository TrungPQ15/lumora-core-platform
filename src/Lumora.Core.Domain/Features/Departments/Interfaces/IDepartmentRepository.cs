using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public sealed record DepartmentMemberRow(Guid UserId, string Email, string? FirstName, string? LastName,
    string? AvatarBlobName, DateTime AddedAt);

public sealed record DepartmentCandidateRow(Guid UserId, string Email, string? FirstName, string? LastName,
    string? AvatarBlobName, Guid? CurrentDepartmentId);

public interface IDepartmentRepository
{
    /// <summary>The tenant's departments, tracked for update.</summary>
    Task<List<DepartmentEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, int>> CountMembersAsync(Guid tenantId, CancellationToken cancellationToken);
    Task AddAsync(DepartmentEntity department, CancellationToken cancellationToken);
    /// <summary>Deletes the department and its memberships.</summary>
    Task RemoveAsync(DepartmentEntity department, CancellationToken cancellationToken);

    Task<(IReadOnlyList<DepartmentMemberRow> Rows, int Total)> ListMembersAsync(Guid tenantId, Guid departmentId,
        string? search, int page, int pageSize, CancellationToken cancellationToken);
    /// <summary>
    /// Active members of the tenant who are not in the department, best matches first: only people without a
    /// department, or also people in another department (to transfer) when <paramref name="includeAssigned"/>.
    /// </summary>
    Task<IReadOnlyList<DepartmentCandidateRow>> ListCandidatesAsync(Guid tenantId, Guid departmentId, string? search,
        bool includeAssigned, int limit, CancellationToken cancellationToken);
    /// <summary>The users among <paramref name="userIds"/> who are active members of the tenant.</summary>
    Task<IReadOnlySet<Guid>> ActiveTenantMembersAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken);
    /// <summary>The department each of these users is in (a person belongs to at most one per tenant).</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> CurrentDepartmentsAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken);
    /// <summary>Removes these users' memberships in the tenant, before they join another department.</summary>
    Task RemoveMembershipsAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);
    Task AddMembersAsync(IEnumerable<DepartmentMemberEntity> members, CancellationToken cancellationToken);
    /// <summary>Which departments of the tenant each of these users belongs to.</summary>
    Task<IReadOnlyList<(Guid UserId, Guid DepartmentId)>> ListMembershipsAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken);
    /// <summary>Removes one membership; false when the user was not a member.</summary>
    Task<bool> RemoveMemberAsync(Guid departmentId, Guid userId, CancellationToken cancellationToken);
}
