using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Notifications.Contracts;
using Lumora.Core.Application.Features.Notifications.Interfaces;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Notifications.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Notifications)]
public sealed class NotificationsController(
    INotificationService notificationService,
    ICurrentUser currentUser,
    ITenantMembershipService tenantMembershipService) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.Notifications.View)]
    [EndpointSummary("List the current user's notifications")]
    [EndpointDescription("Returns a tenant-scoped page and unread totals for the authenticated user.")]
    [ProducesResponseType(typeof(NotificationListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<NotificationListResponse>> List(
        [FromQuery] PageQuery pageQuery,
        [FromQuery] bool unreadOnly,
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        if (!await HasActiveTenantMembershipAsync(currentUser.UserId.Value, cancellationToken))
        {
            return this.ToErrorResult<NotificationListResponse>(TenantErrors.MembershipRequired);
        }

        var result = await notificationService.ListAsync(
            currentUser.UserId.Value,
            currentUser.TenantId,
            unreadOnly,
            pageQuery,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<NotificationListResponse>(result.Error!);
    }

    [HttpPost("{notificationId:guid}/read")]
    [Authorize(Policy = Permissions.Notifications.View)]
    public async Task<IActionResult> MarkRead(
        Guid notificationId,
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        if (!await HasActiveTenantMembershipAsync(currentUser.UserId.Value, cancellationToken))
        {
            return this.ToErrorResult(TenantErrors.MembershipRequired);
        }

        var result = await notificationService.MarkReadAsync(
            currentUser.UserId.Value,
            currentUser.TenantId,
            notificationId,
            cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }

    [HttpPost(ApiRoutes.NotificationsReadAll)]
    [Authorize(Policy = Permissions.Notifications.View)]
    [EndpointSummary("Mark all notifications in the current user's tenant as read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId)
        {
            return this.UnauthorizedError();
        }

        if (currentUser.TenantId is not Guid tenantId ||
            !await HasActiveTenantMembershipAsync(userId, cancellationToken))
        {
            return this.ToErrorResult(TenantErrors.MembershipRequired);
        }

        var result = await notificationService.MarkAllReadAsync(userId, tenantId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpGet("preferences")]
    [Authorize(Policy = Permissions.Settings.View)]
    public async Task<ActionResult<NotificationPreferenceResponse>> GetPreferences(
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var result = await notificationService.GetPreferencesAsync(
            currentUser.UserId.Value,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<NotificationPreferenceResponse>(result.Error!);
    }

    [HttpPut("preferences")]
    [Authorize(Policy = Permissions.Settings.Update)]
    public async Task<ActionResult<NotificationPreferenceResponse>> UpdatePreferences(
        [FromBody] UpdateNotificationPreferencesRequest request,
        CancellationToken cancellationToken)
    {
        if (!currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var result = await notificationService.UpdatePreferencesAsync(
            currentUser.UserId.Value,
            request,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<NotificationPreferenceResponse>(result.Error!);
    }

    private Task<bool> HasActiveTenantMembershipAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return currentUser.TenantId is Guid tenantId
            ? tenantMembershipService.IsActiveMemberAsync(
                tenantId,
                userId,
                cancellationToken)
            : Task.FromResult(false);
    }
}