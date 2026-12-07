using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Statistics;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Statistics.Controllers;

/// <summary>
/// The workspace's activity for its administrators. It reuses the audit permission (Owner and Admin hold it), so no
/// new permission or migration is needed: what people did and what it cost belong to the same readers.
/// </summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.Statistics)]
public sealed class StatisticsController(IWorkspaceStatisticsService service, ICurrentUser currentUser) : ControllerBase
{
    /// <param name="days">7, 30 or 90.</param>
    /// <param name="offsetMinutes">The caller's UTC offset in minutes (420 for Vietnam), so days start at midnight.</param>
    [HttpGet]
    [Authorize(Policy = Permissions.Audit.View)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<WorkspaceStatisticsResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<WorkspaceStatisticsResponse>> Get(
        [FromQuery] int days = 30, [FromQuery] int offsetMinutes = 0, CancellationToken cancellationToken = default)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId)
            return this.ToErrorResult<WorkspaceStatisticsResponse>(TenantErrors.MembershipRequired);
        var result = await service.GetAsync(tenantId, userId, days, offsetMinutes, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<WorkspaceStatisticsResponse>(result.Error!);
    }
}
