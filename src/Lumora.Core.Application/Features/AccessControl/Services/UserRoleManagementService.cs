using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

/// <summary>
/// A person's roles (roles per tenant, 2026-11-26): tenant roles are held in the current tenant; platform roles belong
/// to the account and only holders of "Manage platform roles" see, give or take them. Giving or taking any role needs
/// every permission of that role, and the person must not hold permissions the caller lacks (2026-12-06,
/// <see cref="IAuthorityGuard"/>): a member given "Manage roles" cannot take roles from a SuperAdmin or an Owner.
/// </summary>
public sealed class UserRoleManagementService(
    IUserRoleRepository userRoleRepository,
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    ITenantUserRepository tenantUserRepository,
    ICurrentUser currentUser,
    IUnitOfWork unitOfWork,
    IAuthorityGuard? authorityGuard = null) : IUserRoleManagementService
{
    private readonly IAuthorityGuard authority =
        authorityGuard ?? new AuthorityGuard(currentUser, userRoleRepository);

    private bool CanManagePlatform =>
        currentUser.Permissions.Contains(Permissions.Role.ManagePlatformRoles, StringComparer.Ordinal);

    public async Task<Result<IReadOnlyList<UserRoleResponse>>> ListAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var roles = new List<UserRoleResponse>();
        if (CanManagePlatform)
        {
            roles.AddRange((await userRoleRepository.ListByUserIdRawSqlAsync(userId, cancellationToken)).Select(Map));
        }

        var membership = await MembershipAsync(userId, cancellationToken);
        if (membership is not null)
        {
            roles.AddRange((await userRoleRepository.ListTenantRoleIdsAsync(membership.Id, cancellationToken))
                .Select(roleId => new UserRoleResponse(userId, roleId, null)));
        }

        return Result<IReadOnlyList<UserRoleResponse>>.Success(roles);
    }

    public async Task<Result<UserRoleResponse>> AssignAsync(
        Guid userId,
        CreateUserRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (userId != request.UserId)
        {
            return Result<UserRoleResponse>.Failure(UserRoleErrors.UserIdMismatch);
        }

        if (await userRepository.GetByIdAsync(userId, cancellationToken) is null)
        {
            return Result<UserRoleResponse>.Failure(UserRoleErrors.UserNotFound);
        }

        var role = await roleRepository.GetByIntIdAsync(request.RoleId, cancellationToken);
        if (role is null)
        {
            return Result<UserRoleResponse>.Failure(UserRoleErrors.RoleNotFound);
        }

        var metadata = ParseMetadata(request.Metadata);
        if (!metadata.IsSuccess)
        {
            return Result<UserRoleResponse>.Failure(UserRoleErrors.InvalidMetadata);
        }

        if (role.Scope == PermissionScope.Platform)
        {
            if (!CanManagePlatform)
                return Result<UserRoleResponse>.Failure(UserRoleErrors.PlatformRoleForbidden);
            if (await AuthorityErrorAsync(role, userId, cancellationToken) is { } above)
                return Result<UserRoleResponse>.Failure(above);
            var userRole = new UserRoleEntity { UserId = userId, RoleId = role.Id, Metadata = metadata.Value };
            return await userRoleRepository.InsertRawSqlAsync(userRole, cancellationToken) == 0
                ? Result<UserRoleResponse>.Failure(UserRoleErrors.Duplicate)
                : Result<UserRoleResponse>.Success(Map(userRole));
        }

        var access = await CheckTenantRoleAsync(role, cancellationToken)
            ?? await AuthorityErrorAsync(role, userId, cancellationToken);
        if (access is not null)
        {
            return Result<UserRoleResponse>.Failure(access);
        }

        var membership = await MembershipAsync(userId, cancellationToken);
        if (membership is null)
        {
            return Result<UserRoleResponse>.Failure(UserRoleErrors.NotMember);
        }

        return await userRoleRepository.AddTenantRoleAsync(membership.Id, role.Id, cancellationToken)
            ? Result<UserRoleResponse>.Success(new UserRoleResponse(userId, role.Id, null))
            : Result<UserRoleResponse>.Failure(UserRoleErrors.Duplicate);
    }

    public async Task<Result> UpdateAsync(
        Guid userId,
        int roleId,
        UpdateUserRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CanManagePlatform)
        {
            return Result.Failure(UserRoleErrors.PlatformRoleForbidden);
        }

        if (!await authority.CoversUserAsync(userId, currentUser.TenantId, cancellationToken))
        {
            return Result.Failure(RoleErrors.HigherAuthority);
        }

        var metadata = ParseMetadata(request.Metadata);
        if (!metadata.IsSuccess)
        {
            return Result.Failure(UserRoleErrors.InvalidMetadata);
        }

        var affectedRows = await userRoleRepository.UpdateMetadataRawSqlAsync(
            userId,
            roleId,
            metadata.Value,
            cancellationToken);
        return affectedRows == 0
            ? Result.Failure(UserRoleErrors.NotFound)
            : Result.Success();
    }

    public async Task<Result> RemoveAsync(
        Guid userId,
        int roleId,
        CancellationToken cancellationToken)
    {
        var role = await roleRepository.GetByIntIdAsync(roleId, cancellationToken);
        if (role is null) return Result.Failure(UserRoleErrors.NotFound);
        await using var transaction = await unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        if (role.Scope == PermissionScope.Platform)
        {
            if (!CanManagePlatform) return Result.Failure(UserRoleErrors.PlatformRoleForbidden);
            if (await AuthorityErrorAsync(role, userId, cancellationToken) is { } above) return Result.Failure(above);
            if (await userRoleRepository.DeleteRawSqlAsync(userId, roleId, cancellationToken) == 0)
                return Result.Failure(UserRoleErrors.NotFound);
            if (!await userRoleRepository.HasActiveAdministratorAsync(null, cancellationToken))
                return Result.Failure(RoleErrors.LastAdministrator);
        }
        else
        {
            var access = await CheckTenantRoleAsync(role, cancellationToken)
                ?? await AuthorityErrorAsync(role, userId, cancellationToken);
            if (access is not null) return Result.Failure(access);
            var membership = await MembershipAsync(userId, cancellationToken);
            if (membership is null ||
                await userRoleRepository.RemoveTenantRoleAsync(membership.Id, roleId, cancellationToken) == 0)
                return Result.Failure(UserRoleErrors.NotFound);
            if (!await userRoleRepository.HasActiveAdministratorAsync(membership.TenantId, cancellationToken))
                return Result.Failure(RoleErrors.LastAdministrator);
        }

        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    // The member in the current tenant (not removed), or null.
    private async Task<TenantUserEntity?> MembershipAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId) return null;
        var membership = await tenantUserRepository.GetByTenantAndUserAsync(tenantId, userId, cancellationToken);
        return membership is null || membership.Status == TenantUserStatus.Removed ? null : membership;
    }

    // A tenant role of this tenant (built-in or its own) whose permissions the caller holds.
    private async Task<AppError?> CheckTenantRoleAsync(RoleEntity role, CancellationToken cancellationToken)
    {
        if (currentUser.TenantId is not Guid tenantId || role.TenantId is Guid owner && owner != tenantId)
            return UserRoleErrors.RoleNotFound;
        var granted = await userRoleRepository.ListRolePermissionCodesAsync(role.Id, cancellationToken);
        return authority.Holds(granted) ? null : RoleErrors.PermissionNotHeld;
    }

    // The role is not above the caller, and neither is the person (their platform and current-tenant roles).
    private async Task<AppError?> AuthorityErrorAsync(RoleEntity role, Guid userId, CancellationToken cancellationToken)
    {
        if (!authority.Holds(await userRoleRepository.ListRolePermissionCodesAsync(role.Id, cancellationToken)))
            return RoleErrors.PermissionNotHeld;
        return await authority.CoversUserAsync(userId, currentUser.TenantId, cancellationToken)
            ? null
            : RoleErrors.HigherAuthority;
    }

    private static UserRoleResponse Map(UserRoleEntity userRole)
    {
        return new UserRoleResponse(
            userRole.UserId,
            userRole.RoleId,
            userRole.Metadata?.RootElement.GetRawText());
    }

    private static Result<JsonDocument?> ParseMetadata(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
        {
            return Result<JsonDocument?>.Success(null);
        }

        if (metadata.Length > 10_000)
        {
            return Result<JsonDocument?>.Failure(UserRoleErrors.InvalidMetadata);
        }

        try
        {
            return Result<JsonDocument?>.Success(JsonDocument.Parse(metadata));
        }
        catch (JsonException)
        {
            return Result<JsonDocument?>.Failure(UserRoleErrors.InvalidMetadata);
        }
    }
}
