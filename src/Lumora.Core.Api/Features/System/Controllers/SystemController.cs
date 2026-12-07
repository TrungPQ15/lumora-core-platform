using Lumora.Core.Api.Middlewares;
using Lumora.Core.Api.Constants;
using Lumora.Core.Application.Features.System.Contracts;
using Lumora.Core.Application.Features.System.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.System.Controllers;

[ApiController]
[AllowAnonymous]
[AllowDuringMaintenance]
[Route(ApiRoutes.System)]
public sealed class SystemController(
    ISystemStatusService systemStatusService) : ControllerBase
{
    [HttpGet(ApiRoutes.SystemStatus)]
    public ActionResult<SystemStatusResponse> GetStatus()
    {
        return Ok(systemStatusService.GetStatus());
    }
}
