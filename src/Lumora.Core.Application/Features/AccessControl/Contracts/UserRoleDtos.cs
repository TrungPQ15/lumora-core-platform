namespace Lumora.Core.Application.DTOs;

public record SetUserRolesRequest(IReadOnlyCollection<int> RoleIds);

public record CreateUserRoleRequest(Guid UserId, int RoleId, string? Metadata);

public record UpdateUserRoleRequest(string? Metadata);

public record UserRoleResponse(Guid UserId, int RoleId, string? Metadata);

public record UserRolesResponse(
  Guid UserId,
  IReadOnlyList<RoleSummaryResponse> Roles);