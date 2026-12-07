using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

/// <summary>Platform administration of a tenant's agent categories and allowed function tools.</summary>
[ApiController]
[Authorize]
[Route(ApiRoutes.TenantAgentSettings)]
public sealed class TenantAgentSettingsController(ITenantAgentSettingsService service) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.Tenant.View)]
    [EndpointSummary("Read a tenant's agent categories and the function tools its agents may call")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> Get(Guid tenantId, CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(tenantId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<TenantAgentSettingsResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.TenantAgentSettingsCategories)]
    [Authorize(Policy = Permissions.Tenant.Update)]
    [EndpointSummary("Replace a tenant's ordered agent categories; removed categories leave their agents uncategorized")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> UpdateCategories(Guid tenantId,
        UpdateTenantAgentCategoriesRequest request, CancellationToken cancellationToken)
    {
        var result = await service.UpdateCategoriesAsync(tenantId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<TenantAgentSettingsResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.TenantAgentSettingsFunctions)]
    [Authorize(Policy = Permissions.Tenant.Update)]
    [EndpointSummary("Set the function tools a tenant's agents may call; null allows all")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> UpdateFunctions(Guid tenantId,
        UpdateTenantAgentFunctionsRequest request, CancellationToken cancellationToken)
    {
        var result = await service.UpdateFunctionsAsync(tenantId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<TenantAgentSettingsResponse>(result.Error!);
    }
}

/// <summary>The current tenant's agent categories, for agent editors (same access as the function catalog).</summary>
[ApiController]
[Authorize(Policy = Permissions.Agent.View)]
[Route(ApiRoutes.AgentCategories)]
public sealed class AgentCategoriesController(ITenantAgentSettingsService service, ICurrentTenantService currentTenant) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List the categories agents of the current tenant can be filed under")]
    public async Task<ActionResult<IReadOnlyList<TenantAgentCategoryResponse>>> List(CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Ok(await service.ListCategoriesAsync(tenantId, cancellationToken))
            : this.ToErrorResult<IReadOnlyList<TenantAgentCategoryResponse>>(
                Lumora.Core.Application.Features.Agents.Errors.AgentErrors.TenantContextRequired);
}

/// <summary>
/// The current workspace's agent categories and allowed function tools, managed from Settings by people who manage
/// agent tools (CAN_MANAGE_AGENT_TOOLS); anyone who can view agents can read them.
/// </summary>
[ApiController]
[Route(ApiRoutes.CurrentAgentSettings)]
public sealed class CurrentAgentSettingsController(ITenantAgentSettingsService service, ICurrentTenantService currentTenant) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.Agent.View)]
    [EndpointSummary("Read this workspace's agent categories and the function tools its agents may call")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> Get(CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Respond(await service.GetAsync(tenantId, cancellationToken))
            : this.ToErrorResult<TenantAgentSettingsResponse>(Lumora.Core.Application.Features.Agents.Errors.AgentErrors.TenantContextRequired);

    [HttpPut(ApiRoutes.TenantAgentSettingsCategories)]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Replace this workspace's ordered agent categories")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> UpdateCategories(UpdateTenantAgentCategoriesRequest request,
        CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Respond(await service.UpdateCategoriesAsync(tenantId, request, cancellationToken))
            : this.ToErrorResult<TenantAgentSettingsResponse>(Lumora.Core.Application.Features.Agents.Errors.AgentErrors.TenantContextRequired);

    [HttpPut(ApiRoutes.TenantAgentSettingsFunctions)]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Set the function tools this workspace's agents may call; null allows all")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> UpdateFunctions(UpdateTenantAgentFunctionsRequest request,
        CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Respond(await service.UpdateFunctionsAsync(tenantId, request, cancellationToken))
            : this.ToErrorResult<TenantAgentSettingsResponse>(Lumora.Core.Application.Features.Agents.Errors.AgentErrors.TenantContextRequired);

    [HttpPut(ApiRoutes.TenantAgentSettingsPersonalPlugins)]
    [Authorize(Policy = Permissions.Agent.ManageTools)]
    [EndpointSummary("Set how many personal plugins each person may have on; 0 turns personal plugins off")]
    public async Task<ActionResult<TenantAgentSettingsResponse>> UpdatePersonalPlugins(UpdateTenantAgentPersonalPluginsRequest request,
        CancellationToken cancellationToken) =>
        currentTenant.TenantId is Guid tenantId
            ? Respond(await service.UpdatePersonalPluginsAsync(tenantId, request, cancellationToken))
            : this.ToErrorResult<TenantAgentSettingsResponse>(Lumora.Core.Application.Features.Agents.Errors.AgentErrors.TenantContextRequired);

    private ActionResult<T> Respond<T>(Lumora.Core.Application.Common.Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
