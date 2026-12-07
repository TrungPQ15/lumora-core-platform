using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Services;

/// <summary>
/// Suspending, restoring, removing and deleting people. Since 2026-12-06 the person must not hold permissions the
/// caller lacks (<see cref="IAuthorityGuard"/>), so nobody locks out a SuperAdmin or an Owner above them.
/// </summary>
public sealed class UserManagementService(
    IUserRepository users, IUnitOfWork unitOfWork, IUserRoleRepository userRoles, ITenantUserRepository memberships,
    IAuthorityGuard? authority = null, IDepartmentRepository? departments = null)
    : IUserManagementService
{
    private async Task<bool> AboveCallerAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken) =>
        authority is not null && !await authority.CoversUserAsync(userId, tenantId, cancellationToken);

    public async Task<Result> SetActiveAsync(
        Guid tenantId, Guid userId, Guid actorId, bool active, CancellationToken cancellationToken)
    {
        if (userId == actorId) return Result.Failure(UserErrors.SelfLifecycleChange);
        if (await AboveCallerAsync(userId, tenantId, cancellationToken)) return Result.Failure(RoleErrors.HigherAuthority);
        await using var transaction = await unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        var membership = await MembershipAsync(tenantId, userId, cancellationToken);
        if (membership is null) return Result.Failure(UserErrors.NotFound);
        if (!membership.User.IsVerified) return Result.Failure(UserErrors.VerificationRequired);
        if (active && !membership.User.IsActive) return Result.Failure(UserErrors.AccountInactive);
        if (membership.Status == TenantUserStatus.Invited) return Result.Failure(UserErrors.VerificationRequired);

        var now = DateTime.UtcNow;
        membership.Status = active ? TenantUserStatus.Active : TenantUserStatus.Suspended;
        membership.JoinedAt ??= active ? now : null;
        membership.UpdatedAt = now;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (!active && !await userRoles.HasActiveAdministratorAsync(tenantId, cancellationToken))
            return Result.Failure(RoleErrors.LastAdministrator);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RemoveFromTenantAsync(
        Guid tenantId, Guid userId, Guid actorId, CancellationToken cancellationToken)
    {
        if (userId == actorId) return Result.Failure(UserErrors.SelfLifecycleChange);
        if (await AboveCallerAsync(userId, tenantId, cancellationToken)) return Result.Failure(RoleErrors.HigherAuthority);
        await using var transaction = await unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        var membership = await MembershipAsync(tenantId, userId, cancellationToken);
        if (membership is null) return Result.Failure(UserErrors.NotFound);

        membership.Status = TenantUserStatus.Removed;
        membership.IsDefault = false;
        membership.UpdatedAt = DateTime.UtcNow;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await userRoles.RemoveTenantRolesAsync(membership.Id, cancellationToken);
        // 2026-12-06: a department opens what is shared with it; someone invited back starts without one.
        if (departments is not null)
        {
            await departments.RemoveMembershipsAsync(tenantId, [userId], cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        if (!await userRoles.HasActiveAdministratorAsync(tenantId, cancellationToken))
            return Result.Failure(RoleErrors.LastAdministrator);
        await transaction.CommitAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> DeleteAsync(Guid userId, Guid actorId, CancellationToken cancellationToken)
    {
        if (userId == actorId) return Result.Failure(UserErrors.SelfLifecycleChange);
        if (await AboveCallerAsync(userId, null, cancellationToken)) return Result.Failure(RoleErrors.HigherAuthority);
        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null) return Result.Failure(UserErrors.NotFound);
        if (user.IsActive) return Result.Failure(UserErrors.DeactivateBeforeDelete);

        return await users.TryDeleteUnusedAsync(userId, cancellationToken)
            ? Result.Success()
            : Result.Failure(UserErrors.HasRelatedData);
    }

    private async Task<TenantUserEntity?> MembershipAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var membership = await memberships.GetByTenantAndUserAsync(tenantId, userId, cancellationToken);
        return membership is null || membership.Status == TenantUserStatus.Removed ? null : membership;
    }
}
