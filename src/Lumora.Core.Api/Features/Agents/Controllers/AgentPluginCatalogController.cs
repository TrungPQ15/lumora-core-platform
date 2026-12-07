using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Plugins;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

/// <summary>Phase 22: the plugin catalog every workspace picks from (platform-wide). CAN_MANAGE_PLUGIN_CATALOG.</summary>
[ApiController]
[Authorize(Policy = Permissions.AgentPlugins.ManageCatalog)]
[Route(ApiRoutes.PluginCatalogAdmin)]
public sealed class AgentPluginCatalogController(IAgentPluginCatalogService catalog) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("Every catalog entry (hidden ones too), the sign-in redirect address and the sign-in apps configured on this server")]
    public async Task<ActionResult<AgentPluginCatalogAdminResponse>> List(CancellationToken cancellationToken) =>
        Ok(await catalog.ListAsync(cancellationToken));

    [HttpPost]
    [EndpointSummary("Add a catalog entry")]
    public async Task<ActionResult<AgentPluginCatalogItemResponse>> Create(SaveAgentPluginCatalogEntryRequest request,
        CancellationToken cancellationToken) =>
        Respond(await catalog.CreateAsync(request, cancellationToken));

    [HttpPut("{id:guid}")]
    [EndpointSummary("Change a catalog entry; workspaces' plugins added from it keep their own copy")]
    public async Task<ActionResult<AgentPluginCatalogItemResponse>> Update(Guid id, SaveAgentPluginCatalogEntryRequest request,
        CancellationToken cancellationToken) =>
        Respond(await catalog.UpdateAsync(id, request, cancellationToken));

    [HttpDelete("{id:guid}")]
    [EndpointSummary("Remove a catalog entry; workspaces' plugins added from it stay")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await catalog.DeleteAsync(id, cancellationToken);
        return result.IsSuccess ? NoContent() : this.ToErrorResult(result.Error!);
    }

    private ActionResult<T> Respond<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<T>(result.Error!);
}
