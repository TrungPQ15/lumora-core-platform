using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Services;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Api.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Users)]
public class UsersController : ControllerBase
{
    private readonly IUserQueryService _userQueryService;
    private readonly IUserService _userService;
    private readonly ICurrentUser _currentUser;
    private readonly IUserManagementService _userManagementService;

    public UsersController(
      IUserQueryService userQueryService,
      IUserService userService,
      ICurrentUser currentUser,
      IUserManagementService userManagementService)
    {
        _userQueryService = userQueryService;
        _userService = userService;
        _currentUser = currentUser;
        _userManagementService = userManagementService;
    }

    [HttpGet]
    [Authorize(Policy = Permissions.User.View)]
    public async Task<ActionResult<PagedResult<ManagedUserResponse>>> List(
      [FromQuery] PageQuery pageQuery,
      CancellationToken cancellationToken)
    {
        if (_currentUser.TenantId is not Guid tenantId) return this.ForbiddenTenantError();
        var response = await _userQueryService.ListPaginationAsync(
          tenantId,
          pageQuery,
          cancellationToken);

        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<PagedResult<ManagedUserResponse>>(response.Error!);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Permissions.User.View)]
    public async Task<ActionResult<UserResponse>> GetById(
      [FromRoute] Guid id,
      CancellationToken cancellationToken)
    {
        if (_currentUser.TenantId is not Guid tenantId) return this.ForbiddenTenantError();
        var response = await _userQueryService.GetMemberByIdAsync(
          tenantId,
          id,
          cancellationToken);

        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<UserResponse>(response.Error!);
    }

    [HttpPost("{id:guid}/activate")]
    [Authorize(Policy = Permissions.User.Activate)]
    [EndpointSummary("Resume a person's membership in the current tenant")]
    [EndpointDescription("Requires User.Activate. The account itself must be active and verified.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Activate(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid actorId) return this.UnauthorizedError();
        if (_currentUser.TenantId is not Guid tenantId) return this.ForbiddenTenantError();
        var result = await _userManagementService.SetActiveAsync(tenantId, id, actorId, true, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = Permissions.User.Deactivate)]
    [EndpointSummary("Suspend a person's membership in the current tenant")]
    [EndpointDescription("Requires User.Deactivate. The account and its other tenants are unchanged; suspending yourself or the last person able to manage roles here is refused.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid actorId) return this.UnauthorizedError();
        if (_currentUser.TenantId is not Guid tenantId) return this.ForbiddenTenantError();
        var result = await _userManagementService.SetActiveAsync(tenantId, id, actorId, false, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpDelete("{id:guid}/membership")]
    [Authorize(Policy = Permissions.User.Manage)]
    [EndpointSummary("Remove a person from the current tenant")]
    [EndpointDescription("Requires User.Manage. Ends the membership and drops the person's roles in this tenant; the account stays.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveFromTenant(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid actorId) return this.UnauthorizedError();
        if (_currentUser.TenantId is not Guid tenantId) return this.ForbiddenTenantError();
        var result = await _userManagementService.RemoveFromTenantAsync(tenantId, id, actorId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Permissions.User.Delete)]
    [EndpointSummary("Delete an inactive account only when no retained application data exists")]
    [EndpointDescription("Requires User.Delete. Self-deletion is forbidden; memberships and retained application data block deletion.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not Guid actorId) return this.UnauthorizedError();
        var result = await _userManagementService.DeleteAsync(id, actorId, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPut("me")]
    [Authorize(Policy = Permissions.Settings.Update)]
    public async Task<ActionResult<UserResponse>> UpdateProfile(
      [FromBody] UpdateProfileRequest request,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _userService.UpdateProfileAsync(
          _currentUser.UserId.Value,
          request,
          cancellationToken);
        return response.IsSuccess
          ? Ok(response.Value)
          : this.ToErrorResult<UserResponse>(response.Error!);
    }

    [HttpPost("me/password")]
    [Authorize(Policy = Permissions.Settings.Update)]
    public async Task<IActionResult> ChangePassword(
      [FromBody] ChangePasswordRequest request,
      CancellationToken cancellationToken)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return this.UnauthorizedError();
        }

        var response = await _userService.ChangePasswordAsync(
          _currentUser.UserId.Value,
          request,
          cancellationToken);
        return response.IsSuccess
          ? NoContent()
          : this.ToErrorResult(response.Error!);
    }
}
