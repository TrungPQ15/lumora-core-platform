using System.Text.Json;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Sessions;

// Stable event type names of the session log (Phase 16).
public static class AgentSessionEventTypes
{
    public const string SessionStarted = "session.started";
    public const string UserMessage = "message.user";
    public const string AssistantMessage = "message.assistant";
    public const string ClarificationAsked = "clarification.asked";
    public const string ClarificationAnswered = "clarification.answered";
    // Phase 19: connector calls waiting for the person, and the person's decisions.
    public const string ApprovalRequested = "approval.requested";
    public const string ApprovalDecided = "approval.decided";
    public const string ProposalDecided = "proposal.decided";
    public const string EventReceived = "event.received";
    public const string OutputReturned = "output.returned";
    public const string VersionChanged = "version.changed";
    public const string RunFailed = "run.failed";
}

public static class AgentSessionActors
{
    public const string Person = "Person";
    public const string Agent = "Agent";
    public const string Automation = "Automation";
    public const string System = "System";
}

// Appends events to a session's log within the caller's unit of work, numbering them in order. One instance serves one
// request; payloads are bounded and never carry prompts or file contents.
public sealed class AgentSessionEventLog(IAgentSessionEventRepository events)
{
    private readonly Dictionary<Guid, long> _last = [];

    public async Task AppendAsync(Guid tenantId, Guid sessionId, bool isNewSession, string type, string actor, Guid? actorUserId,
        Guid? runId, object? payload, CancellationToken cancellationToken)
    {
        if (!_last.TryGetValue(sessionId, out var last))
            last = isNewSession ? 0 : await events.GetLastSequenceAsync(sessionId, cancellationToken);
        _last[sessionId] = ++last;
        events.Add(new AgentSessionEventEntity
        {
            TenantId = tenantId,
            SessionId = sessionId,
            Sequence = last,
            Type = type,
            Actor = actor,
            ActorUserId = actorUserId,
            RunId = runId,
            Payload = payload is null ? null : JsonSerializer.SerializeToDocument(payload, AgentSessionSetupJson.Options)
        });
    }
}
