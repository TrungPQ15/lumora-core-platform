using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

// Phase 14: an administrator sets how many days the files of archived agents are kept (0 = kept while archived).
// Reading needs CAN_VIEW_AGENT; changing it is the tenant's retention, so it needs CAN_MANAGE_RETENTION (2026-11-27:
// the CAN_DELETE_AGENT policy also admits members through their per-agent roles).
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.AgentRetentionSettings)]
public sealed class AgentRetentionSettingsController(IAgentFileRetentionService retention, TenantRequestScope scope) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.Agent.View)]
    [EndpointSummary("How many days the files of archived agents are kept (0 = off)")]
    public async Task<ActionResult<AgentRetentionSettingsResponse>> Get(CancellationToken cancellationToken)
    {
        var (tenantId, _, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<AgentRetentionSettingsResponse>(error);
        return Ok(await retention.GetSettingsAsync(tenantId, cancellationToken));
    }

    [HttpPut]
    [Authorize(Policy = Permissions.Settings.ManageRetention)]
    [EndpointSummary("Set how many days the files of archived agents are kept (0 = off, at most 3650)")]
    public async Task<ActionResult<AgentRetentionSettingsResponse>> Update([FromBody] UpdateAgentRetentionSettingsRequest request,
        CancellationToken cancellationToken)
    {
        var (tenantId, userId, error) = await scope.ResolveAsync(cancellationToken);
        if (error is not null) return this.ToErrorResult<AgentRetentionSettingsResponse>(error);
        var result = await retention.UpdateSettingsAsync(tenantId, userId, request, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentRetentionSettingsResponse>(result.Error!);
    }
}
