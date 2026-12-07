using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Extensions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Sessions;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

// Phase 16 (after Palantir's Agent Manager): agent sessions beyond the chat thread.
[ApiController]
[Authorize]
[Route(ApiRoutes.Agents)]
public sealed class AgentSessionsController(
    IAgentSessionViewService sessionViews,
    IAgentSessionVersionService sessionVersions,
    ICurrentUser currentUser,
    ICurrentTenantService currentTenant,
    ITenantMembershipService tenantMembershipService,
    IAgentAccessService agentAccess) : ControllerBase
{
    // Sessions automations started with the agent, for its managers; personal chats are never listed (P16-D2).
    [HttpGet(ApiRoutes.AgentSessions)]
    [Authorize(policy: Permissions.Agent.Update)]
    public async Task<ActionResult<IReadOnlyList<AgentChatSessionResponse>>> List([FromRoute] Guid agentId, CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, AgentAccessRequirement.Update, cancellationToken) is { } error)
            return this.ToErrorResult<IReadOnlyList<AgentChatSessionResponse>>(error);
        var result = await sessionViews.ListForManagerAsync(currentTenant.TenantId!.Value, agentId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<IReadOnlyList<AgentChatSessionResponse>>(result.Error!);
    }

    // A session's event timeline: its owner, or a manager of the agent for sessions that did not start in a chat.
    // Agent.Chat covers both: owners chat, and the agent access check below decides who may manage.
    [HttpGet(ApiRoutes.AgentSessionTimeline)]
    [Authorize(policy: Permissions.Agent.Chat)]
    public async Task<ActionResult<AgentSessionTimelineResponse>> Timeline([FromRoute] Guid agentId, [FromRoute] Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, null, cancellationToken) is { } error)
            return this.ToErrorResult<AgentSessionTimelineResponse>(error);
        var canManage = await agentAccess.AuthorizeAsync(currentTenant.TenantId!.Value, currentUser.UserId!.Value, agentId,
            AgentAccessRequirement.Update, cancellationToken) is null;
        var result = await sessionViews.GetTimelineAsync(currentTenant.TenantId.Value, currentUser.UserId.Value, agentId, sessionId,
            canManage, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentSessionTimelineResponse>(result.Error!);
    }

    // The session's owner moves it to the agent's latest published version.
    [HttpPost(ApiRoutes.AgentChatSessionVersion)]
    [Authorize(policy: Permissions.Agent.Chat)]
    public async Task<ActionResult<AgentChatSessionResponse>> UseLatestVersion([FromRoute] Guid agentId, [FromRoute] Guid sessionId,
        CancellationToken cancellationToken)
    {
        if (await ScopeErrorAsync(agentId, AgentAccessRequirement.Chat, cancellationToken) is { } error)
            return this.ToErrorResult<AgentChatSessionResponse>(error);
        var result = await sessionVersions.UseLatestVersionAsync(currentTenant.TenantId!.Value, currentUser.UserId!.Value, agentId,
            sessionId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : this.ToErrorResult<AgentChatSessionResponse>(result.Error!);
    }

    private async Task<AppError?> ScopeErrorAsync(Guid agentId, AgentAccessRequirement? requirement, CancellationToken cancellationToken)
    {
        if (currentTenant.TenantId is not Guid tenantId) return AgentErrors.TenantContextRequired;
        if (currentUser.UserId is not Guid userId) return AgentErrors.UserContextRequired;
        if (!await tenantMembershipService.IsActiveMemberAsync(tenantId, userId, cancellationToken)) return AgentErrors.TenantMembershipRequired;
        return requirement is { } needed ? await agentAccess.AuthorizeAsync(tenantId, userId, agentId, needed, cancellationToken) : null;
    }
}
