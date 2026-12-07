using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Audit.Controllers;

[ApiController]
[Authorize]
[Route(ApiRoutes.AuditLogs)]
public sealed class AuditLogsController(
    IAuditLogQueryService service, ICurrentUser currentUser) : ControllerBase
{
    /// <summary>Returns the current tenant's filtered, paginated system and payment audit trail.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.Audit.View)]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType<AuditLogPageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AuditLogPageResponse>> List(
        [FromQuery] AuditLogQuery query, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId) return this.UnauthorizedError();
        if (currentUser.TenantId is not Guid tenantId)
            return this.ToErrorResult<AuditLogPageResponse>(TenantErrors.MembershipRequired);
        var result = await service.ListAsync(tenantId, userId, query, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AuditLogPageResponse>(result.Error!);
    }
}
