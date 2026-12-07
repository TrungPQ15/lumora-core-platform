using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Validators;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Services;

/// <summary>
/// Roles seen from the current tenant (roles per tenant, 2026-11-26): the built-in roles every tenant shares, the
/// tenant's own roles and, for holders of "Manage platform roles", the platform roles. A tenant changes only its own
/// roles; built-in and platform roles need "Manage platform roles"; Owner always keeps every tenant permission.
/// Nobody gives a role a permission they do not have, and nobody changes a role holding permissions they do not have
/// (2026-12-06, <see cref="IAuthorityGuard"/>): "Manage platform roles" is no longer an exception.
/// </summary>
public sealed class RoleService : IRoleService
{
    private readonly IRoleRepository _roleRepository;
    private readonly IRolePermissionRepository _rolePermissionRepository;
    private readonly IPermissionRepository _permissionRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserRoleRepository _userRoleRepository;
    private readonly ICurrentUser _currentUser;

    public RoleService(
      IRoleRepository roleRepository,
      IRolePermissionRepository rolePermissionRepository,
      IPermissionRepository permissionRepository,
      IUnitOfWork unitOfWork,
      IUserRoleRepository userRoleRepository,
      ICurrentUser currentUser)
    {
        _roleRepository = roleRepository;
        _rolePermissionRepository = rolePermissionRepository;
        _permissionRepository = permissionRepository;
        _unitOfWork = unitOfWork;
        _userRoleRepository = userRoleRepository;
        _currentUser = currentUser;
    }

    private bool CanManagePlatform =>
      _currentUser.Permissions.Contains(Permissions.Role.ManagePlatformRoles, StringComparer.Ordinal);

    public async Task<PagedResult<RoleResponse>> GetRolesAsync(
      PageQuery pageQuery,
      CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pageQuery);

        var page = PaginationDefaults.GetPage(pageQuery.Page);
        var pageSize = PaginationDefaults.GetPageSize(pageQuery.PageSize);
        var tenantId = _currentUser.TenantId;
        var totalItems = await _roleRepository.CountBySearchAsync(
          pageQuery.SearchTerm,
          tenantId,
          CanManagePlatform,
          cancellationToken);
        var roles = await _roleRepository.ListWithPermissionsAsync(
          page,
          pageSize,
          pageQuery.SearchTerm,
          tenantId,
          CanManagePlatform,
          cancellationToken);

        return new PagedResult<RoleResponse>(
          roles.Select(Map).ToList(),
          page,
          (int)Math.Ceiling(totalItems / (double)pageSize),
          pageSize,
          totalItems);
    }

    public async Task<Result<RoleResponse>> GetByIdAsync(
      int roleId,
      CancellationToken cancellationToken)
    {
        var role = await FindVisibleAsync(roleId, cancellationToken);
        return role is null
          ? Result<RoleResponse>.Failure(RoleErrors.NotFound)
          : Result<RoleResponse>.Success(Map(role));
    }

    public async Task<Result<RoleResponse>> CreateAsync(
      CreateRoleRequest request,
      CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<RoleResponse>.Failure(RoleErrors.NameRequired);
        }

        var scope = string.Equals(request.Scope, nameof(PermissionScope.Platform), StringComparison.OrdinalIgnoreCase)
          ? PermissionScope.Platform
          : PermissionScope.Tenant;
        if (scope == PermissionScope.Platform && !CanManagePlatform)
        {
            return Result<RoleResponse>.Failure(RoleErrors.ReadOnly);
        }

        var tenantId = scope == PermissionScope.Tenant ? _currentUser.TenantId : null;
        if (scope == PermissionScope.Tenant && tenantId is null)
        {
            return Result<RoleResponse>.Failure(RoleErrors.TenantRequired);
        }

        if (await _roleRepository.NameExistsAsync(name, tenantId, null, cancellationToken))
        {
            return Result<RoleResponse>.Failure(RoleErrors.Duplicate);
        }

        var permissionError = await CheckPermissionsAsync(scope, request.PermissionIds, new HashSet<int>(), cancellationToken);
        if (permissionError is not null)
        {
            return Result<RoleResponse>.Failure(permissionError);
        }

        var role = new RoleEntity
        {
            Name = name,
            Description = request.Description?.Trim() ?? string.Empty,
            Scope = scope,
            TenantId = tenantId
        };
        foreach (var permissionId in request.PermissionIds.Distinct())
        {
            role.RolePermissions.Add(new RolePermissionEntity
            {
                Role = role,
                PermissionId = permissionId
            });
        }

        await _roleRepository.AddAsync(role, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var createdRole = await _roleRepository.GetByIntIdAsync(role.Id, cancellationToken);
        return createdRole is null
          ? Result<RoleResponse>.Failure(RoleErrors.NotFound)
          : Result<RoleResponse>.Success(Map(createdRole));
    }

    public async Task<Result<RoleResponse>> UpdateAsync(
      int roleId,
      UpdateRoleRequest request,
      CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var role = await FindVisibleAsync(roleId, cancellationToken);
        if (role is null)
        {
            return Result<RoleResponse>.Failure(RoleErrors.NotFound);
        }

        if (EditError(role) is { } editError)
        {
            return Result<RoleResponse>.Failure(editError);
        }

        var name = request.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<RoleResponse>.Failure(RoleErrors.NameRequired);
        }

        if (await _roleRepository.NameExistsAsync(name, role.TenantId, roleId, cancellationToken))
        {
            return Result<RoleResponse>.Failure(RoleErrors.Duplicate);
        }

        role.Name = name;
        role.Description = request.Description?.Trim() ?? string.Empty;
        role.UpdatedAt = DateTime.UtcNow;
        _roleRepository.Update(role);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result<RoleResponse>.Success(Map(role));
    }

    public async Task<Result> DeleteAsync(int roleId, CancellationToken cancellationToken)
    {
        if (roleId is DefaultRoles.SuperAdminId or DefaultRoles.MemberId or DefaultRoles.OwnerId or DefaultRoles.AdminId)
            return Result.Failure(RoleErrors.BuiltIn);
        var role = await FindVisibleAsync(roleId, cancellationToken);
        if (role is null)
        {
            return Result.Failure(RoleErrors.NotFound);
        }

        if (EditError(role) is { } editError)
        {
            return Result.Failure(editError);
        }

        if (await _roleRepository.HasAssignmentsAsync(roleId, cancellationToken))
        {
            return Result.Failure(RoleErrors.HasAssignments);
        }

        _roleRepository.Delete(role);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<RoleResponse>> SetPermissionsAsync(
      int roleId,
      SetRolePermissionsRequest request,
      CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (roleId == DefaultRoles.OwnerId)
        {
            return Result<RoleResponse>.Failure(RoleErrors.OwnerFixed);
        }

        await using var transaction = await _unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        var role = await FindVisibleAsync(roleId, cancellationToken);
        if (role is null)
        {
            return Result<RoleResponse>.Failure(RoleErrors.NotFound);
        }

        if (EditError(role) is { } editError)
        {
            return Result<RoleResponse>.Failure(editError);
        }

        var existingPermissions = await _rolePermissionRepository.ListByRoleIdAsync(
          roleId,
          cancellationToken);
        var permissionError = await CheckPermissionsAsync(role.Scope, request.PermissionIds,
          existingPermissions.Select(grant => grant.PermissionId).ToHashSet(), cancellationToken);
        if (permissionError is not null)
        {
            return Result<RoleResponse>.Failure(permissionError);
        }

        foreach (var rolePermission in existingPermissions)
        {
            _rolePermissionRepository.Delete(rolePermission);
        }

        await AddPermissionsAsync(roleId, request.PermissionIds, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (!await KeepsAdministratorAsync(role, cancellationToken))
            return Result<RoleResponse>.Failure(RoleErrors.LastAdministrator);
        await transaction.CommitAsync(cancellationToken);

        var updatedRole = await _roleRepository.GetByIntIdAsync(roleId, cancellationToken);
        return updatedRole is null
          ? Result<RoleResponse>.Failure(RoleErrors.NotFound)
          : Result<RoleResponse>.Success(Map(updatedRole));
    }

    public async Task<Result> SetActiveAsync(int roleId, bool active, CancellationToken cancellationToken)
    {
        if (!active && roleId == DefaultRoles.OwnerId) return Result.Failure(RoleErrors.OwnerFixed);
        await using var transaction = await _unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        var role = await FindVisibleAsync(roleId, cancellationToken);
        if (role is null) return Result.Failure(RoleErrors.NotFound);
        if (EditError(role) is { } editError) return Result.Failure(editError);
        role.IsActive = active;
        role.UpdatedAt = DateTime.UtcNow;
        _roleRepository.Update(role);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        if (!active && !await KeepsAdministratorAsync(role, cancellationToken))
            return Result.Failure(RoleErrors.LastAdministrator);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    private async Task<RoleEntity?> FindVisibleAsync(int roleId, CancellationToken cancellationToken)
    {
        var role = await _roleRepository.GetByIntIdAsync(roleId, cancellationToken);
        return role is not null && IsVisible(role) ? role : null;
    }

    private bool IsVisible(RoleEntity role) => role.Scope == PermissionScope.Platform
      ? CanManagePlatform
      : role.TenantId is null || role.TenantId == _currentUser.TenantId;

    // A tenant changes its own roles; built-in and platform roles need "Manage platform roles"; Owner is fixed; and
    // nobody changes a role that holds a permission they do not have (it would let them strip someone above them).
    private bool IsEditable(RoleEntity role) => EditError(role) is null;

    private AppError? EditError(RoleEntity role) =>
      role.Id == DefaultRoles.OwnerId ||
      !(role.Scope == PermissionScope.Platform || role.TenantId is null
        ? CanManagePlatform
        : role.TenantId == _currentUser.TenantId)
        ? RoleErrors.ReadOnly
        : HoldsEveryPermissionOf(role) ? null : RoleErrors.HigherAuthority;

    private bool HoldsEveryPermissionOf(RoleEntity role)
    {
        var held = _currentUser.Permissions.ToHashSet(StringComparer.Ordinal);
        return role.RolePermissions.All(grant => grant.Permission is not null && held.Contains(grant.Permission.Code));
    }

    // A change to a built-in role reaches every tenant; the Owner role (fixed) keeps each tenant administrable.
    private Task<bool> KeepsAdministratorAsync(RoleEntity role, CancellationToken cancellationToken) =>
      role.Scope == PermissionScope.Platform
        ? _userRoleRepository.HasActiveAdministratorAsync(null, cancellationToken)
        : role.TenantId is Guid tenantId
          ? _userRoleRepository.HasActiveAdministratorAsync(tenantId, cancellationToken)
          : Task.FromResult(true);

    private async Task<AppError?> CheckPermissionsAsync(
      PermissionScope scope,
      IReadOnlyCollection<int>? permissionIds,
      IReadOnlySet<int> alreadyGranted,
      CancellationToken cancellationToken)
    {
        if (permissionIds is null)
        {
            return RoleErrors.InvalidPermission;
        }

        var permissions = (await _permissionRepository.ListAsync(cancellationToken)).ToDictionary(permission => permission.Id);
        var requested = permissionIds.Distinct().ToArray();
        if (!requested.All(permissions.ContainsKey))
        {
            return RoleErrors.InvalidPermission;
        }

        if (requested.Any(id => permissions[id].Scope != scope))
        {
            return RoleErrors.WrongScope;
        }

        var held = _currentUser.Permissions.ToHashSet(StringComparer.Ordinal);
        return requested.Where(id => !alreadyGranted.Contains(id)).All(id => held.Contains(permissions[id].Code))
          ? null
          : RoleErrors.PermissionNotHeld;
    }

    private async Task AddPermissionsAsync(
      int roleId,
      IReadOnlyCollection<int> permissionIds,
      CancellationToken cancellationToken)
    {
        foreach (var permissionId in permissionIds.Distinct())
        {
            await _rolePermissionRepository.AddAsync(
              new RolePermissionEntity
              {
                  RoleId = roleId,
                  PermissionId = permissionId
              },
              cancellationToken);
        }
    }

    private RoleResponse Map(RoleEntity role)
    {
        var permissions = role.RolePermissions
          .Where(rolePermission => rolePermission.Permission is not null)
          .Select(rolePermission => new PermissionResponse(
            rolePermission.Permission.Id,
            rolePermission.Permission.Code,
            rolePermission.Permission.Type,
            rolePermission.Permission.Metadata,
            rolePermission.Permission.Scope.ToString()))
          .ToList();

        return new RoleResponse(role.Id, role.Name, role.Description, permissions, role.IsActive,
          role.Scope.ToString(), role.IsBuiltIn, IsEditable(role));
    }
}
