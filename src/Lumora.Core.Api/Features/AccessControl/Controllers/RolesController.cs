using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Api.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Roles)]
public class RolesController : ControllerBase
{
    private readonly IRoleService _roleService;

    public RolesController(IRoleService roleService)
    {
        _roleService = roleService;
    }

    [HttpGet]
    [Authorize(Policy = Permissions.Role.View)]
    public async Task<ActionResult<PagedResult<RoleResponse>>> List(
      [FromQuery] PageQuery pageQuery,
      CancellationToken cancellationToken)
    {
        var res = await _roleService.GetRolesAsync(pageQuery, cancellationToken);
        return Ok(res);
    }

    [HttpGet("{roleId:int}")]
    [Authorize(Policy = Permissions.Role.View)]
    public async Task<ActionResult<RoleResponse>> GetById(
        int roleId,
        CancellationToken cancellationToken)
    {
        var result = await _roleService.GetByIdAsync(roleId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<RoleResponse>(result.Error!);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.Role.Create)]
    public async Task<ActionResult<RoleResponse>> Create(
        [FromBody] CreateRoleRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _roleService.CreateAsync(request, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(GetById), new { roleId = result.Value!.Id }, result.Value)
            : this.ToErrorResult<RoleResponse>(result.Error!);
    }

    [HttpPut("{roleId:int}")]
    [Authorize(Policy = Permissions.Role.Update)]
    public async Task<ActionResult<RoleResponse>> Update(
        int roleId,
        [FromBody] UpdateRoleRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _roleService.UpdateAsync(roleId, request, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<RoleResponse>(result.Error!);
    }

    [HttpPut("{roleId:int}/permissions")]
    [Authorize(Policy = Permissions.Role.Assign)]
    public async Task<ActionResult<RoleResponse>> SetPermissions(
        int roleId,
        [FromBody] SetRolePermissionsRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _roleService.SetPermissionsAsync(
            roleId,
            request,
            cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : this.ToErrorResult<RoleResponse>(result.Error!);
    }

    [HttpPost("{roleId:int}/activate")]
    [Authorize(Policy = Permissions.Role.Activate)]
    [EndpointSummary("Reactivate a role while retaining assignments and permissions")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Activate(int roleId, CancellationToken cancellationToken)
    {
        var result = await _roleService.SetActiveAsync(roleId, true, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpPost("{roleId:int}/deactivate")]
    [Authorize(Policy = Permissions.Role.Deactivate)]
    [EndpointSummary("Deactivate any role unless doing so removes the last recovery administrator")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deactivate(int roleId, CancellationToken cancellationToken)
    {
        var result = await _roleService.SetActiveAsync(roleId, false, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    [HttpDelete("{roleId:int}")]
    [Authorize(Policy = Permissions.Role.Delete)]
    public async Task<IActionResult> Delete(
        int roleId,
        CancellationToken cancellationToken)
    {
        var result = await _roleService.DeleteAsync(roleId, cancellationToken);
        return result.IsSuccess
            ? NoContent()
            : this.ToErrorResult(result.Error!);
    }
}