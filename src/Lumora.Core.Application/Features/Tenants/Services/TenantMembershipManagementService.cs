using Lumora.Core.Application.Services;
using Lumora.Core.Application.Errors;
using FluentValidation;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Tenants.Services;

public sealed class TenantMembershipManagementService(
    ITenantRepository tenantRepository,
    ITenantUserRepository tenantUserRepository,
    IUserRepository userRepository,
    IUserRoleRepository userRoleRepository,
    IUnitOfWork unitOfWork,
    IValidator<AddTenantMemberRequest> addMemberValidator,
    IValidator<UpdateTenantMemberRequest> updateMemberValidator,
    IAuthorityGuard? authority = null,
    IDepartmentRepository? departments = null) : ITenantMembershipManagementService
{
    // 2026-12-06: a member holding permissions the caller lacks is not changed or removed (IAuthorityGuard).
    private async Task<bool> AboveCallerAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
        authority is not null && !await authority.CoversUserAsync(userId, tenantId, cancellationToken);

    public async Task<Result<PagedResult<TenantManagementMemberResponse>>> ListAsync(
        Guid tenantId,
        PageQuery query,
        CancellationToken cancellationToken)
    {
        if (await tenantRepository.GetByIdAsync(tenantId, cancellationToken) is null)
        {
            return Result<PagedResult<TenantManagementMemberResponse>>.Failure(
                TenantErrors.TenantManagementNotFound);
        }

        var page = Math.Max(query.Page ?? 1, 1);
        var pageSize = Math.Clamp(query.PageSize ?? 20, 1, 100);
        var memberships = await tenantUserRepository.ListForTenantAsync(
            tenantId,
            page,
            pageSize,
            query.SearchTerm,
            cancellationToken);
        var totalItems = await tenantUserRepository.CountForTenantAsync(
            tenantId,
            query.SearchTerm,
            cancellationToken);

        return Result<PagedResult<TenantManagementMemberResponse>>.Success(new(
            memberships.Select(MapMember).ToArray(),
            page,
            (int)Math.Ceiling((double)totalItems / pageSize),
            pageSize,
            totalItems));
    }

    public async Task<Result<IReadOnlyList<TenantMemberCandidateResponse>>> ListCandidatesAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken)
    {
        if (await tenantRepository.GetByIdAsync(tenantId, cancellationToken) is null)
            return Result<IReadOnlyList<TenantMemberCandidateResponse>>.Failure(TenantErrors.TenantManagementNotFound);
        var term = searchTerm?.Trim();
        if (term is { Length: > 100 }) term = term[..100];
        var users = await tenantUserRepository.ListMemberCandidatesAsync(tenantId, term, 20, cancellationToken);
        return Result<IReadOnlyList<TenantMemberCandidateResponse>>.Success(users.Select(user => new TenantMemberCandidateResponse(
            user.Id, user.Email, user.FullName,
            Lumora.Core.Application.Features.Branding.BrandingImages.UserAvatarUrl(user.Id, user.AvatarBlobName))).ToArray());
    }

    public async Task<Result<TenantManagementMemberResponse>> AddAsync(
        Guid tenantId,
        AddTenantMemberRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await addMemberValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantValidation.ToError(validation));
        }

        var tenant = await tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.TenantManagementNotFound);
        }

        if (!tenant.IsActive)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.TenantInactive);
        }

        var user = await userRepository.GetUserAsync(request.Email.Trim(), cancellationToken);
        if (user is null)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.UserNotFound);
        }

        if (user.IsVerified && !user.IsActive)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.UserInactive);
        }

        var membership = await tenantUserRepository.GetByTenantAndUserAsync(
            tenantId,
            user.Id,
            cancellationToken);
        if (membership is not null && membership.Status != TenantUserStatus.Removed)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.MemberAlreadyExists);
        }

        var now = DateTime.UtcNow;
        var status = user.IsActive && user.IsVerified
            ? TenantUserStatus.Active
            : TenantUserStatus.Invited;
        var isDefault = await ShouldBeDefaultAsync(user.Id, cancellationToken);

        if (membership is null)
        {
            membership = new TenantUserEntity
            {
                TenantId = tenantId,
                UserId = user.Id,
                Status = status,
                IsDefault = isDefault,
                JoinedAt = status == TenantUserStatus.Active ? now : null,
                InvitedAt = status == TenantUserStatus.Invited ? now : null,
                CreatedAt = now,
                UpdatedAt = now
            };
            membership.GrantRole(DefaultRoles.MemberId);
            await tenantUserRepository.AddAsync(membership, cancellationToken);
        }
        else
        {
            await GrantMemberIfReturningAsync(membership, cancellationToken);
            membership.Status = status;
            membership.IsDefault = isDefault;
            membership.JoinedAt = status == TenantUserStatus.Active ? now : null;
            membership.InvitedAt = status == TenantUserStatus.Invited ? now : null;
            membership.UpdatedAt = now;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantManagementMemberResponse>.Success(MapMember(membership, user));
    }

    public async Task<Result<TenantManagementMemberResponse>> UpdateAsync(
        Guid tenantId,
        Guid userId,
        UpdateTenantMemberRequest request,
        CancellationToken cancellationToken)
    {
        var validation = await updateMemberValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantValidation.ToError(validation));
        }

        var membership = await tenantUserRepository.GetByTenantAndUserAsync(
            tenantId,
            userId,
            cancellationToken);
        if (membership is null || membership.Status == TenantUserStatus.Removed)
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.MemberNotFound);
        }

        if (await AboveCallerAsync(tenantId, userId, cancellationToken))
        {
            return Result<TenantManagementMemberResponse>.Failure(RoleErrors.HigherAuthority);
        }

        if (request.Status == TenantUserStatus.Active &&
            (!membership.User.IsActive || !membership.User.IsVerified))
        {
            return Result<TenantManagementMemberResponse>.Failure(TenantErrors.UserInactive);
        }

        var now = DateTime.UtcNow;
        if (request.IsDefault)
        {
            var userMemberships = await tenantUserRepository.ListByUserIdAsync(userId, cancellationToken);
            foreach (var otherMembership in userMemberships.Where(item =>
                item.Id != membership.Id && item.IsDefault))
            {
                otherMembership.IsDefault = false;
                otherMembership.UpdatedAt = now;
            }
        }

        membership.Status = request.Status;
        membership.IsDefault = request.Status == TenantUserStatus.Active && request.IsDefault;
        membership.JoinedAt = request.Status == TenantUserStatus.Active
            ? membership.JoinedAt ?? now
            : null;
        membership.InvitedAt = request.Status == TenantUserStatus.Invited
            ? membership.InvitedAt ?? now
            : membership.InvitedAt;
        membership.UpdatedAt = now;

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<TenantManagementMemberResponse>.Success(MapMember(membership));
    }

    public async Task<Result> RemoveAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var membership = await tenantUserRepository.GetByTenantAndUserAsync(
            tenantId,
            userId,
            cancellationToken);
        if (membership is null || membership.Status == TenantUserStatus.Removed)
        {
            return Result.Failure(TenantErrors.MemberNotFound);
        }

        if (await AboveCallerAsync(tenantId, userId, cancellationToken))
        {
            return Result.Failure(RoleErrors.HigherAuthority);
        }

        membership.Status = TenantUserStatus.Removed;
        membership.IsDefault = false;
        membership.UpdatedAt = DateTime.UtcNow;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await userRoleRepository.RemoveTenantRolesAsync(membership.Id, cancellationToken);
        // 2026-12-06: someone invited back starts without the departments (and what they shared) they had.
        if (departments is not null)
        {
            await departments.RemoveMembershipsAsync(tenantId, [userId], cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        return Result.Success();
    }

    public async Task<Result> PreparePublicSignupAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var tenant = await tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result.Failure(TenantErrors.TenantManagementNotFound);
        }

        if (!tenant.IsActive)
        {
            return Result.Failure(TenantErrors.TenantInactive);
        }

        if (tenant.AccessMode != TenantAccessMode.Public)
        {
            return Result.Failure(TenantErrors.RegistrationDisabled);
        }

        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(TenantErrors.UserNotFound);
        }

        var membership = await tenantUserRepository.GetByTenantAndUserAsync(
            tenantId,
            userId,
            cancellationToken);
        if (membership is not null && membership.Status != TenantUserStatus.Removed)
        {
            return membership.Status == TenantUserStatus.Suspended
                ? Result.Failure(TenantErrors.MembershipRequired)
                : Result.Success();
        }

        var now = DateTime.UtcNow;
        var status = user.IsActive && user.IsVerified
            ? TenantUserStatus.Active
            : TenantUserStatus.Invited;
        var isDefault = await ShouldBeDefaultAsync(userId, cancellationToken);
        if (membership is null)
        {
            membership = new TenantUserEntity
            {
                TenantId = tenantId,
                UserId = userId,
                Status = status,
                IsDefault = isDefault,
                JoinedAt = status == TenantUserStatus.Active ? now : null,
                InvitedAt = status == TenantUserStatus.Invited ? now : null,
                CreatedAt = now,
                UpdatedAt = now
            };
            membership.GrantRole(DefaultRoles.MemberId);
            await tenantUserRepository.AddAsync(membership, cancellationToken);
        }
        else
        {
            await GrantMemberIfReturningAsync(membership, cancellationToken);
            membership.Status = status;
            membership.IsDefault = isDefault;
            membership.JoinedAt = status == TenantUserStatus.Active ? now : null;
            membership.InvitedAt = status == TenantUserStatus.Invited ? now : null;
            membership.UpdatedAt = now;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> EnsurePublicMembershipAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var tenant = await tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result.Failure(TenantErrors.TenantManagementNotFound);
        }

        if (!tenant.IsActive)
        {
            return Result.Failure(TenantErrors.TenantInactive);
        }

        if (tenant.AccessMode != TenantAccessMode.Public)
        {
            return Result.Failure(TenantErrors.RegistrationDisabled);
        }

        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(TenantErrors.UserNotFound);
        }

        if (!user.IsActive || !user.IsVerified)
        {
            return Result.Failure(TenantErrors.UserInactive);
        }

        var membership = await tenantUserRepository.GetByTenantAndUserAsync(
            tenantId,
            userId,
            cancellationToken);
        if (membership?.Status == TenantUserStatus.Suspended)
        {
            return Result.Failure(TenantErrors.MembershipRequired);
        }

        var now = DateTime.UtcNow;
        var isDefault = await ShouldBeDefaultAsync(userId, cancellationToken);
        if (membership is null)
        {
            membership = new TenantUserEntity
            {
                TenantId = tenantId,
                UserId = userId,
                Status = TenantUserStatus.Active,
                IsDefault = isDefault,
                JoinedAt = now,
                CreatedAt = now,
                UpdatedAt = now
            };
            membership.GrantRole(DefaultRoles.MemberId);
            await tenantUserRepository.AddAsync(membership, cancellationToken);
        }
        else if (membership.Status != TenantUserStatus.Active)
        {
            await GrantMemberIfReturningAsync(membership, cancellationToken);
            membership.Status = TenantUserStatus.Active;
            membership.IsDefault = isDefault;
            membership.JoinedAt ??= now;
            membership.InvitedAt = null;
            membership.UpdatedAt = now;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> ActivateInvitedMembershipsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var user = await userRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure(TenantErrors.UserNotFound);
        }

        if (!user.IsActive || !user.IsVerified)
        {
            return Result.Failure(TenantErrors.UserInactive);
        }

        var invitedMemberships = await tenantUserRepository.ListInvitedByUserIdAsync(
            userId,
            cancellationToken);
        if (invitedMemberships.Count == 0)
        {
            return Result.Success();
        }

        var activeMemberships = await tenantUserRepository.ListActiveByUserIdAsync(
            userId,
            cancellationToken);
        var hasDefaultMembership = activeMemberships.Any(membership => membership.IsDefault);
        var now = DateTime.UtcNow;
        foreach (var membership in invitedMemberships)
        {
            membership.Status = TenantUserStatus.Active;
            membership.JoinedAt ??= now;
            membership.InvitedAt = null;
            membership.IsDefault = !hasDefaultMembership;
            membership.UpdatedAt = now;
            hasDefaultMembership |= membership.IsDefault;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    // Someone coming back after being removed has no roles left there: they return as Member.
    private async Task GrantMemberIfReturningAsync(TenantUserEntity membership, CancellationToken cancellationToken)
    {
        if (membership.Status == TenantUserStatus.Removed)
            await userRoleRepository.AddTenantRoleAsync(membership.Id, DefaultRoles.MemberId, cancellationToken);
    }

    private async Task<bool> ShouldBeDefaultAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var memberships = await tenantUserRepository.ListActiveByUserIdAsync(userId, cancellationToken);
        return memberships.Count == 0;
    }

    private static TenantManagementMemberResponse MapMember(TenantUserEntity membership) =>
        MapMember(membership, membership.User);

    private static TenantManagementMemberResponse MapMember(
        TenantUserEntity membership,
        UserEntity user) =>
        new(
            membership.UserId,
            user.Email,
            user.FirstName,
            user.LastName,
            membership.Status,
            membership.IsDefault,
            user.IsVerified,
            user.IsActive);
}
