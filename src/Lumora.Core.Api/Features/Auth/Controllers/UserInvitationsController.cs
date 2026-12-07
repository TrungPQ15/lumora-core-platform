using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lumora.Core.Api.Controllers;

[ApiController]
[Route(ApiRoutes.UserInvitations)]
public sealed class UserInvitationsController(
    IUserInvitationService invitations, IUserInvitationManagementService management, ICurrentUser currentUser)
    : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = Permissions.User.Manage)]
    [EnableRateLimiting("twoFactor")]
    [EndpointSummary("Invite a recipient to the current tenant")]
    [EndpointDescription("Durably saves a one-use, 48-hour invitation and an encrypted email outbox entry. Delivery is asynchronous.")]
    [ProducesResponseType<UserInvitationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserInvitationResponse>> Invite(
        InviteUserRequest request, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid actorId || currentUser.TenantId is not Guid tenantId)
            return this.UnauthorizedError();
        var result = await invitations.InviteAsync(tenantId, actorId, request, cancellationToken);
        return result.IsSuccess ? Accepted(result.Value) : this.ToErrorResult<UserInvitationResponse>(result.Error!);
    }

    [HttpGet]
    [Authorize(Policy = Permissions.User.Manage)]
    [EndpointSummary("List the invitations of the current tenant")]
    [ProducesResponseType<PagedResult<UserInvitationListItemResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<UserInvitationListItemResponse>>> List(
        [FromQuery] UserInvitationListQuery query, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid actorId || currentUser.TenantId is not Guid tenantId)
            return this.UnauthorizedError();
        var result = await management.ListAsync(tenantId, actorId, query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<PagedResult<UserInvitationListItemResponse>>(result.Error!);
    }

    [HttpPost("{id:guid}/resend")]
    [Authorize(Policy = Permissions.User.Manage)]
    [EnableRateLimiting("twoFactor")]
    [EndpointSummary("Send a new invitation link to the same email")]
    [EndpointDescription("The previous link stops working. The 60-second cooldown of new invitations applies.")]
    [ProducesResponseType<UserInvitationResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<UserInvitationResponse>> Resend(Guid id, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid actorId || currentUser.TenantId is not Guid tenantId)
            return this.UnauthorizedError();
        var result = await management.ResendAsync(tenantId, actorId, id, cancellationToken);
        return result.IsSuccess ? Accepted(result.Value) : this.ToErrorResult<UserInvitationResponse>(result.Error!);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Permissions.User.Manage)]
    [EndpointSummary("Revoke an invitation that was not accepted")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid actorId || currentUser.TenantId is not Guid tenantId)
            return this.UnauthorizedError();
        var result = await management.RevokeAsync(tenantId, actorId, id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost("inspect")]
    [AllowAnonymous]
    [EnableRateLimiting("twoFactor")]
    [EndpointSummary("Inspect a valid invitation without consuming it")]
    [ProducesResponseType<UserInvitationDetailsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UserInvitationDetailsResponse>> Inspect(
        UserInvitationTokenRequest request, CancellationToken cancellationToken)
    {
        var result = await invitations.InspectAsync(request.Token, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<UserInvitationDetailsResponse>(result.Error!);
    }

    [HttpPost("accept")]
    [AllowAnonymous]
    [EnableRateLimiting("twoFactor")]
    [EndpointSummary("Accept an invitation and set a password only for a new account")]
    [EndpointDescription("Existing recipients must be authenticated as the invited account, including its normal 2FA flow. No password reset is performed.")]
    [ProducesResponseType<AcceptedUserInvitationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AcceptedUserInvitationResponse>> Accept(
        AcceptUserInvitationRequest request, [FromServices] Lumora.Core.Application.Features.Legal.ILegalDocumentService legal,
        CancellationToken cancellationToken)
    {
        var result = await invitations.AcceptAsync(request, currentUser.UserId, cancellationToken);
        if (!result.IsSuccess) return this.ToErrorResult<AcceptedUserInvitationResponse>(result.Error!);
        if (request.AcceptLegal && result.Value!.UserId != Guid.Empty)
            await legal.AcceptAsync(result.Value.UserId, result.Value.TenantId, null, cancellationToken);
        return Ok(result.Value);
    }
}
