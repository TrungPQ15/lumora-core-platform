namespace Lumora.Core.Application.Features.Departments;

/// <summary>One department; the client builds the tree from ParentId.</summary>
public sealed record DepartmentResponse(Guid Id, Guid? ParentId, string Name, string? Description, int MemberCount,
    DateTime CreatedAt, DateTime UpdatedAt);

public sealed record SaveDepartmentRequest(string? Name, string? Description, Guid? ParentId);

public sealed record DepartmentMemberResponse(Guid UserId, string Email, string? FirstName, string? LastName,
    string? AvatarUrl, DateTime AddedAt);

/// <summary>CurrentDepartment is the path of the department the person is in now, when listed for a transfer.</summary>
public sealed record DepartmentMemberCandidateResponse(Guid UserId, string Email, string? FirstName, string? LastName,
    string? AvatarUrl, string? CurrentDepartment = null);

/// <summary>People already in another department are refused unless MoveFromOtherDepartments transfers them.</summary>
public sealed record AddDepartmentMembersRequest(IReadOnlyList<Guid>? UserIds, bool MoveFromOtherDepartments = false);

public sealed record AddDepartmentMembersResponse(int Added, int AlreadyMembers, int Moved = 0);

public sealed record TransferDepartmentMemberRequest(Guid? DepartmentId);

public sealed record DepartmentMembersQuery
{
    public string? SearchTerm { get; init; }
    public int? Page { get; init; }
    public int? PageSize { get; init; }
}
