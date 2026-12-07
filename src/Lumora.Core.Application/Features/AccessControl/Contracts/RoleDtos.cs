namespace Lumora.Core.Application.DTOs;

/// <summary>A new role: in the current tenant, or a platform role (<c>Scope = "Platform"</c>).</summary>
public record CreateRoleRequest(
  string Name,
  string? Description,
  IReadOnlyCollection<int> PermissionIds,
  string? Scope = null);

public record UpdateRoleRequest(
  string Name,
  string? Description);

public record RoleSummaryResponse(int Id, string Name, string Description);

/// <summary>
/// Role configuration and its persisted activation state. <c>Scope</c> is <c>Platform</c> or <c>Tenant</c>;
/// <c>IsBuiltIn</c> marks the roles every tenant shares; <c>IsEditable</c> says whether the caller may change it.
/// </summary>
public sealed record RoleResponse(
  int Id,
  string Name,
  string Description,
  IReadOnlyList<PermissionResponse>? Permissions,
  bool IsActive = true,
  string Scope = "Tenant",
  bool IsBuiltIn = false,
  bool IsEditable = true);