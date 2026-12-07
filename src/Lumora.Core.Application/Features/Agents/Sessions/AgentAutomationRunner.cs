using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Access;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Sessions;

// The Run agent automation effect (Phase 16): a new session of the agent for the automation's principal, started with
// the agent's initial message and the inputs from the trigger. The principal must still be a member with chat access to
// the agent. Proposals the agent makes still wait for a person.
public sealed class AgentAutomationRunner(
    IDelegatedPrincipalService principals,
    IAgentRepository agents,
    IAgentVersionRepository versions,
    IAgentChatCommandService chat,
    IAgentChatSessionRepository? sessions = null) : IOntologyAgentRunner
{
    // Send event to session (Phase 16): only sessions this principal's automations started with the agent, while idle.
    public async Task<Result<string>> SendEventAsync(Guid tenantId, Guid principalUserId, Guid agentId, Guid? sessionId, string text,
        CancellationToken cancellationToken)
    {
        if (sessions is null) return Result<string>.Failure(AgentChatErrors.SessionNotFound);
        if (string.IsNullOrWhiteSpace(text))
            return Result<string>.Failure(AgentChatErrors.InvalidSessionInputs("AGENT_AUTOMATION_EVENT_MESSAGE_REQUIRED", "The event needs a message."));
        if (!await principals.CanContinueAsync(tenantId, principalUserId, [agentId], cancellationToken))
            return Result<string>.Failure(AgentErrors.NotFound with { Message = "The automation's owner cannot chat with this agent." });
        var candidates = await sessions.ListForAgentAsync(tenantId, agentId, AgentSessionOrigin.Automation, 50, cancellationToken);
        var target = candidates.FirstOrDefault(session => session.UserId == principalUserId &&
            (sessionId is Guid id ? session.Id == id : session.State != AgentSessionState.Completed));
        if (target is null) return Result<string>.Failure(AgentChatErrors.SessionNotFound);
        if (target.State == AgentSessionState.Completed) return Result<string>.Failure(AgentChatErrors.SessionCompleted);
        if (target.State == AgentSessionState.WaitingForInput) return Result<string>.Failure(AgentChatErrors.EventWhileWaiting);

        var reply = await chat.SendMessageAsync(new SendAgentChatMessageCommand(agentId, tenantId, principalUserId, target.Id, "",
            Origin: AgentSessionOrigin.Automation, SessionEvent: text), cancellationToken);
        return reply.IsSuccess
            ? Result<string>.Success($"Agent session {target.Id} received the event.")
            : Result<string>.Failure(reply.Error!);
    }

    public async Task<Result<string>> RunAsync(Guid tenantId, Guid principalUserId, Guid agentId,
        IReadOnlyDictionary<string, JsonElement> inputs, CancellationToken cancellationToken)
    {
        if (!await principals.CanContinueAsync(tenantId, principalUserId, [agentId], cancellationToken))
            return Result<string>.Failure(AgentErrors.NotFound with { Message = "The automation's owner cannot chat with this agent." });
        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null) return Result<string>.Failure(AgentErrors.NotFound);
        var latest = await versions.GetLatestAsync(tenantId, agentId, cancellationToken);
        var setup = latest is not null ? AgentVersions.Read(latest.Snapshot)?.SessionSetup : AgentSessionSetupJson.Read(agent.SessionSetup);
        if (string.IsNullOrWhiteSpace(setup?.InitialMessage))
            return Result<string>.Failure(AgentChatErrors.InvalidSessionInputs("AGENT_AUTOMATION_INITIAL_MESSAGE_REQUIRED", "The agent needs an initial message to run from an automation."));

        var reply = await chat.SendMessageAsync(new SendAgentChatMessageCommand(agentId, tenantId, principalUserId, null,
            setup.InitialMessage, Inputs: inputs, Origin: AgentSessionOrigin.Automation), cancellationToken);
        if (!reply.IsSuccess) return Result<string>.Failure(reply.Error!);
        var outcome = setup.EndsWithOutput ? "returned its output" : "answered";
        return Result<string>.Success($"Agent session {reply.Value!.SessionId} {outcome}.");
    }
}
