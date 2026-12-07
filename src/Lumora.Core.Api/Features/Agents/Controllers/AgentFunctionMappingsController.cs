using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Features.Agents.Mappings;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

[ApiController]
[Authorize(Policy = Permissions.Agent.ManageMapping)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.AgentMappings)]
public sealed class AgentFunctionMappingsController(IAgentFunctionMappingService service) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List product functions with their assigned agent and the assignable tenant agents")]
    public async Task<ActionResult<AgentFunctionMappingsResponse>> Get(CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentFunctionMappingsResponse>(result.Error!);
    }

    [HttpPut(ApiRoutes.AgentMappingByKey)]
    [EndpointSummary("Assign an agent to a product function, or clear it with a null agent")]
    public async Task<ActionResult<AgentFunctionMappingResponse>> Update(
        [FromRoute] string functionKey, [FromBody] UpdateAgentFunctionMappingRequest request,
        CancellationToken cancellationToken)
    {
        var result = await service.UpdateAsync(functionKey, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentFunctionMappingResponse>(result.Error!);
    }
}
