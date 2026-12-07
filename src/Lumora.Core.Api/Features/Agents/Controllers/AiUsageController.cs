using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.Ai)]
public sealed class AiUsageController(IAiUsageQueryService service, ICurrentUser currentUser) : ControllerBase
{
    /// <summary>Returns tenant-scoped completed-turn cost estimates; unknown costs remain explicitly counted.</summary>
    [HttpGet(ApiRoutes.AiUsage)]
    [Authorize(Policy = Permissions.Audit.View)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<AiUsageResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<AiUsageResponse>> Get(
        [FromQuery] AiUsageQuery query, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId)
            return this.ToErrorResult<AiUsageResponse>(TenantErrors.MembershipRequired);
        var result = await service.ReadAsync(tenantId, userId, query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AiUsageResponse>(result.Error!);
    }
}
