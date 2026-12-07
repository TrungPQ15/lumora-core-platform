using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Navigation;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Navigation.Controllers;

/// <summary>How the current tenant groups its menu: everyone reads it, CAN_MANAGE_NAVIGATION arranges it.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.NavigationLayout)]
public sealed class NavigationLayoutController(
    INavigationLayoutService service, ICurrentTenantService currentTenant, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Read the menu groups of the current workspace (null groups: the default layout)")]
    public async Task<ActionResult<NavigationLayoutResponse>> Get(CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Ok(await service.GetAsync(tenantId, cancellationToken))
            : this.ToErrorResult<NavigationLayoutResponse>(NavigationLayoutErrors.TenantRequired);

    [HttpPut]
    [Authorize(Policy = Permissions.Navigation.Manage)]
    [EndpointSummary("Arrange the menu groups of the current workspace for everyone in it; null groups restore the default")]
    public async Task<ActionResult<NavigationLayoutResponse>> Update(UpdateNavigationLayoutRequest request,
        CancellationToken cancellationToken)
    {
        if (currentTenant.TenantId is not Guid tenantId)
            return this.ToErrorResult<NavigationLayoutResponse>(NavigationLayoutErrors.TenantRequired);
        if (currentUser.UserId is not Guid userId) return Unauthorized();
        var result = await service.UpdateAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<NavigationLayoutResponse>(result.Error!);
    }
}
