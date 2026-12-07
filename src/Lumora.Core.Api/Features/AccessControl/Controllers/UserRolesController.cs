using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Api.Controllers.AccessControl;

[ApiController]
[Authorize]
[Route(ApiRoutes.Users + "/{userId:guid}/roles")]
public class UserRolesController : ControllerBase
{
    private readonly IUserRoleManagementService _userRoleService;

    public UserRolesController(IUserRoleManagementService userRoleService)
    {
        _userRoleService = userRoleService;
    }

    [HttpGet]
    [Authorize(Policy = Permissions.Role.View)]
    public async Task<ActionResult<IReadOnlyList<UserRoleResponse>>> List(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var result = await _userRoleService.ListAsync(
            userId,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<IReadOnlyList<UserRoleResponse>>(result.Error!);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.Role.Assign)]
    public async Task<ActionResult<UserRoleResponse>> Assign(
        Guid userId,
        [FromBody] CreateUserRoleRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _userRoleService.AssignAsync(
            userId,
            request,
            cancellationToken);
        if (!result.IsSuccess)
        {
            return this.ToErrorResult<UserRoleResponse>(result.Error!);
        }

        return CreatedAtAction(
            nameof(List),
            new { userId },
            result.Value);
    }

    [HttpPut("{roleId:int}")]
    [Authorize(Policy = Permissions.Role.Assign)]
    public async Task<IActionResult> Update(
        Guid userId,
        int roleId,
        [FromBody] UpdateUserRoleRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _userRoleService.UpdateAsync(
            userId,
            roleId,
            request,
            cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }

    [HttpDelete("{roleId:int}")]
    [Authorize(Policy = Permissions.Role.Assign)]
    public async Task<IActionResult> Remove(
        Guid userId,
        int roleId,
        CancellationToken cancellationToken)
    {
        var result = await _userRoleService.RemoveAsync(
            userId,
            roleId,
            cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }
}
