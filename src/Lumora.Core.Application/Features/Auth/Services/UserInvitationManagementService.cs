using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Auth.Errors;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Validators;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Auth.Services;

public sealed class UserInvitationManagementService(
    IUserInvitationRepository invitations,
    ITenantUserRepository memberships,
    IUserInvitationService invitationService,
    IAdminActionAuditor auditor,
    IUnitOfWork unitOfWork,
    TimeProvider clock) : IUserInvitationManagementService
{
    public async Task<Result<PagedResult<UserInvitationListItemResponse>>> ListAsync(
        Guid tenantId, Guid actorId, UserInvitationListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!await memberships.IsActiveMemberAsync(tenantId, actorId, cancellationToken))
            return Result<PagedResult<UserInvitationListItemResponse>>.Failure(UserInvitationErrors.Forbidden);

        var now = clock.GetUtcNow().UtcDateTime;
        var page = PaginationDefaults.GetPage(query.Page);
        var pageSize = PaginationDefaults.GetPageSize(query.PageSize);
        var (items, total) = await invitations.ListForTenantAsync(
            tenantId, query.SearchTerm, query.Status, now, page, pageSize, cancellationToken);
        return Result<PagedResult<UserInvitationListItemResponse>>.Success(new PagedResult<UserInvitationListItemResponse>(
            items.Select(row => ToResponse(row, now)).ToList(),
            page, (int)Math.Ceiling(total / (double)pageSize), pageSize, total));
    }

    public async Task<Result<UserInvitationResponse>> ResendAsync(
        Guid tenantId, Guid actorId, Guid invitationId, CancellationToken cancellationToken)
    {
        if (!await memberships.IsActiveMemberAsync(tenantId, actorId, cancellationToken))
            return Result<UserInvitationResponse>.Failure(UserInvitationErrors.Forbidden);
        var invitation = await invitations.GetForTenantAsync(tenantId, invitationId, cancellationToken);
        if (invitation is null) return Result<UserInvitationResponse>.Failure(UserInvitationErrors.NotFound);
        if (invitation.AcceptedAt is not null) return Result<UserInvitationResponse>.Failure(UserInvitationErrors.AlreadyAccepted);
        if (await invitations.IsActiveMemberEmailAsync(tenantId, invitation.Email, cancellationToken))
            return Result<UserInvitationResponse>.Failure(UserInvitationErrors.AlreadyMember);

        // The same rules as a new invitation: 60-second cooldown, a fresh 48-hour link, the old link invalid.
        var result = await invitationService.InviteAsync(
            tenantId, actorId, new InviteUserRequest(invitation.Email, invitation.PortalOrigin), cancellationToken);
        if (result.IsSuccess && auditor.CanAudit)
            await auditor.RecordAsync(AuditActions.UserInvitationResent, AuditEntityTypes.UserInvitation, invitation.Id,
                new { invitation.Email }, cancellationToken);
        return result;
    }

    public async Task<Result> RevokeAsync(Guid tenantId, Guid actorId, Guid invitationId, CancellationToken cancellationToken)
    {
        if (!await memberships.IsActiveMemberAsync(tenantId, actorId, cancellationToken))
            return Result.Failure(UserInvitationErrors.Forbidden);
        var invitation = await invitations.GetForTenantAsync(tenantId, invitationId, cancellationToken);
        if (invitation is null) return Result.Failure(UserInvitationErrors.NotFound);
        if (invitation.AcceptedAt is not null) return Result.Failure(UserInvitationErrors.AlreadyAccepted);

        invitations.Delete(invitation);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (auditor.CanAudit)
            await auditor.RecordAsync(AuditActions.UserInvitationRevoked, AuditEntityTypes.UserInvitation, invitation.Id,
                new { invitation.Email }, cancellationToken);
        return Result.Success();
    }

    private static UserInvitationListItemResponse ToResponse(UserInvitationListRow row, DateTime now)
    {
        var invitation = row.Invitation;
        // Membership counts however the person joined, so the list never shows a member as still invited.
        var status = invitation.AcceptedAt is not null ? UserInvitationStatus.Accepted
            : row.IsMember ? UserInvitationStatus.Joined
            : invitation.ExpiresAt <= now ? UserInvitationStatus.Expired
            : UserInvitationStatus.Pending;
        var joinedAt = row.MemberJoinedAt ?? invitation.AcceptedAt;
        return new(
            invitation.Id,
            invitation.Email,
            status,
            Utc(invitation.RequestedAt),
            invitation.QueuedAt is { } sent ? Utc(sent) : null,
            Utc(invitation.ExpiresAt),
            invitation.AcceptedAt is { } accepted ? Utc(accepted) : null,
            row.IsMember && joinedAt is { } joined ? Utc(joined) : null);
    }

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
