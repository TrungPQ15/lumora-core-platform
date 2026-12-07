using System.Security.Cryptography;
using System.Text;
using Lumora.Identity.Platform.Abstractions.Interfaces;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Auth.Services;

public sealed class UserInvitationService(
    IUserInvitationRepository invitations,
    ITenantRepository tenants,
    ITenantUserRepository memberships,
    IUserRepository users,
    IPasswordService passwords,
    IIdentitySecretProtector protector,
    IUnitOfWork unitOfWork,
    TimeProvider clock) : IUserInvitationService
{
    public async Task<Result<UserInvitationResponse>> InviteAsync(
        Guid tenantId, Guid actorId, InviteUserRequest request, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        if (!await memberships.IsActiveMemberAsync(tenantId, actorId, cancellationToken))
            return Result<UserInvitationResponse>.Failure(UserInvitationErrors.Forbidden);

        var tenant = await tenants.GetForManagementAsync(tenantId, cancellationToken);
        if (tenant?.IsActive != true)
            return Result<UserInvitationResponse>.Failure(UserInvitationErrors.Unavailable);
        if (!TryPortalOrigin(request.PortalOrigin, tenant, out var origin))
            return Result<UserInvitationResponse>.Failure(UserInvitationErrors.InvalidOrigin);

        var email = request.Email.Trim().ToLowerInvariant();
        var user = await users.GetUserAsync(email, cancellationToken);
        if (user is not null)
        {
            if (!user.IsActive || !user.IsVerified)
                return Result<UserInvitationResponse>.Failure(UserInvitationErrors.Unavailable);
            var membership = await memberships.GetByTenantAndUserAsync(tenantId, user.Id, cancellationToken);
            if (membership?.Status == TenantUserStatus.Active)
                return Result<UserInvitationResponse>.Failure(UserInvitationErrors.AlreadyMember);
            if (membership is not null && membership.Status != TenantUserStatus.Invited)
                return Result<UserInvitationResponse>.Failure(UserInvitationErrors.Unavailable);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var invitation = await invitations.FindAsync(tenantId, email, cancellationToken);
        if (invitation is not null && invitation.RequestedAt.AddSeconds(60) > now)
            return Result<UserInvitationResponse>.Failure(UserInvitationErrors.Cooldown);

        if (invitation is null)
        {
            invitation = new UserInvitationEntity { TenantId = tenantId, Email = email };
            await invitations.AddAsync(invitation, cancellationToken);
        }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        invitation.TokenHash = HashToken(token);
        invitation.ProtectedToken = protector.Protect(token);
        invitation.PortalOrigin = origin;
        invitation.RequestedAt = now;
        invitation.ExpiresAt = now.AddHours(48);
        invitation.QueuedAt = null;
        invitation.AcceptedAt = null;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result<UserInvitationResponse>.Success(new(email, new(invitation.ExpiresAt)));
    }

    public async Task<Result<UserInvitationDetailsResponse>> InspectAsync(string token, CancellationToken cancellationToken)
    {
        var invitation = await GetValidAsync(token, cancellationToken);
        if (invitation is null)
            return Result<UserInvitationDetailsResponse>.Failure(UserInvitationErrors.Invalid);
        var user = await users.GetUserAsync(invitation.Email, cancellationToken);
        return Result<UserInvitationDetailsResponse>.Success(new(
            invitation.Email, invitation.Tenant.DisplayName ?? invitation.Tenant.Name,
            user is not null, new(invitation.ExpiresAt)));
    }

    public async Task<Result> ValidateSignInAsync(string token, Guid userId, CancellationToken cancellationToken)
    {
        var invitation = await GetValidAsync(token, cancellationToken);
        var user = await users.GetByIdAsync(userId, cancellationToken);
        return invitation is not null && user?.IsActive == true && user.IsVerified &&
            string.Equals(user.Email, invitation.Email, StringComparison.OrdinalIgnoreCase)
            ? Result.Success()
            : Result.Failure(UserInvitationErrors.Invalid);
    }

    public async Task<Result<AcceptedUserInvitationResponse>> AcceptAsync(
        AcceptUserInvitationRequest request, Guid? actorId, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginAuthorizationChangeAsync(cancellationToken);
        var invitation = await GetValidAsync(request.Token, cancellationToken);
        if (invitation is null)
            return Result<AcceptedUserInvitationResponse>.Failure(UserInvitationErrors.Invalid);

        var user = await users.GetUserAsync(invitation.Email, cancellationToken);
        if (user is null)
        {
            if (actorId.HasValue)
                return Result<AcceptedUserInvitationResponse>.Failure(UserInvitationErrors.SignInRequired);
            if (string.IsNullOrEmpty(request.Password) || request.Password.Length is < 8 or > 256)
                return Result<AcceptedUserInvitationResponse>.Failure(UserErrors.PasswordRequired);
            user = new UserEntity
            {
                Email = invitation.Email,
                FirstName = request.FirstName?.Trim(),
                LastName = request.LastName?.Trim(),
                IsActive = true,
                IsVerified = true
            };
            user.PasswordHash = passwords.HashPassword(user, request.Password);
            await users.AddAsync(user, cancellationToken);
        }
        else
        {
            if (actorId != user.Id || request.Password is not null)
                return Result<AcceptedUserInvitationResponse>.Failure(UserInvitationErrors.SignInRequired);
            if (!user.IsActive || !user.IsVerified)
                return Result<AcceptedUserInvitationResponse>.Failure(UserInvitationErrors.Unavailable);
        }

        var membership = await memberships.GetByTenantAndUserAsync(invitation.TenantId, user.Id, cancellationToken);
        if (membership is not null && membership.Status is not (TenantUserStatus.Invited or TenantUserStatus.Active))
            return Result<AcceptedUserInvitationResponse>.Failure(UserInvitationErrors.Unavailable);
        var now = clock.GetUtcNow().UtcDateTime;
        if (membership is null)
        {
            var defaultTenantId = await memberships.GetDefaultActiveTenantIdAsync(user.Id, cancellationToken);
            membership = new TenantUserEntity
            {
                TenantId = invitation.TenantId,
                UserId = user.Id,
                IsDefault = !defaultTenantId.HasValue
            };
            // Roles per tenant (2026-11-26): joining a tenant gives Member there.
            membership.GrantRole(DefaultRoles.MemberId);
            await memberships.AddAsync(membership, cancellationToken);
        }
        membership.Status = TenantUserStatus.Active;
        membership.JoinedAt ??= now;
        membership.UpdatedAt = now;
        invitation.AcceptedAt = now;
        invitation.ProtectedToken = null;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result<AcceptedUserInvitationResponse>.Success(new(invitation.TenantId, user.Id));
    }

    private async Task<UserInvitationEntity?> GetValidAsync(string token, CancellationToken cancellationToken)
    {
        if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return null;
        var invitation = await invitations.FindByHashAsync(HashToken(token.ToUpperInvariant()), cancellationToken);
        return invitation is not null && invitation.AcceptedAt is null &&
            invitation.ExpiresAt > clock.GetUtcNow().UtcDateTime && invitation.Tenant.IsActive
            ? invitation : null;
    }

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static bool TryPortalOrigin(string value, TenantEntity tenant, out string origin)
    {
        origin = string.Empty;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback) ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            !tenant.Domains.Any(domain => domain.IsActive &&
                string.Equals(domain.HostName, uri.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)))
            return false;
        origin = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }
}
