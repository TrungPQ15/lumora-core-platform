namespace Lumora.Core.Application.DTOs;

public record SetRolePermissionsRequest(IReadOnlyCollection<int> PermissionIds);