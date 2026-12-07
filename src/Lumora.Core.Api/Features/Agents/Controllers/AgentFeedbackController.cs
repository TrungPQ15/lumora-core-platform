using Lumora.Core.Api.Constants;
using Lumora.Core.Api.Features.Ontology.Controllers;
using Lumora.Core.Application.Features.Agents.Feedback;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Lumora.Core.Api.Features.Agents.Controllers;

// Per-answer feedback (Phase 17). The service checks the caller's access to the agent and that the chat is theirs.
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(ApiRoutes.Agents)]
public sealed class AgentFeedbackController(IAgentFeedbackService feedback, TenantRequestScope scope) : ControllerBase
{
    [HttpPut(ApiRoutes.AgentChatMessageFeedback)]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Rate an answer in your own conversation helpful or not helpful (null clears the rating)")]
    public Task<ActionResult<AgentMessageFeedbackResponse>> Rate(Guid agentId, Guid sessionId, Guid messageId,
        [FromBody] AgentMessageFeedbackRequest request, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => feedback.RateAsync(tenantId, userId, agentId, sessionId, messageId, request, cancellationToken),
            cancellationToken);

    [HttpGet(ApiRoutes.AgentFeedbackSummary)]
    [Authorize(Policy = Permissions.Agent.Update)]
    [EndpointSummary("How many answers of the agent were rated helpful or not helpful (counts only)")]
    public Task<ActionResult<AgentFeedbackSummaryResponse>> Summary(Guid agentId, CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => feedback.SummaryAsync(tenantId, userId, agentId, cancellationToken), cancellationToken);

    [HttpGet(ApiRoutes.AgentFeedbackMine)]
    [Authorize(Policy = Permissions.Agent.Chat)]
    [EndpointSummary("Your own rated answers of the agent, newest first")]
    public Task<ActionResult<IReadOnlyList<AgentRatedAnswerResponse>>> Mine(Guid agentId, [FromQuery] AgentMessageFeedback? rating,
        CancellationToken cancellationToken) =>
        this.RunAsync(scope, (tenantId, userId) => feedback.ListOwnAsync(tenantId, userId, agentId, rating, cancellationToken), cancellationToken);
}
