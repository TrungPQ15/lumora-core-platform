using System.Security;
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
[Route(ApiRoutes.Permissions)]
public class PermissionsController : ControllerBase
{
    private IPermissionService _permissionService;


    public PermissionsController(IPermissionService permissionService)
    {
        _permissionService = permissionService;
    }

    [HttpGet]
    [Authorize(Policy = Permissions.Role.View)]
    public async Task<ActionResult<IReadOnlyList<PermissionGroupResponse>>> List(
      CancellationToken cancellationToken)
    {
        var res = await _permissionService.GetAllPersAsync(cancellationToken);

        if (res.IsSuccess)
        {
            return Ok(res.Value);
        }

        return this.ToErrorResult<IReadOnlyList<PermissionGroupResponse>>(res.Error!);
    }
}