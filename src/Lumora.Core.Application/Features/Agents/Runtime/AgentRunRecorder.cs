using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Runtime;

// Builds the trace entities for one run from loop events and bounds every stored value.
// It never saves; the caller decides when changes are persisted.
public sealed class AgentRunRecorder
{
    public const string ReasoningStepName = "reasoning";

    private readonly StringBuilder _reasoningText = new();
    private readonly Dictionary<Guid, AgentRunStepEntity> _toolSteps = [];
    private AgentRunStepEntity? _reasoning;

    // A run records either a chat thread (sessionId) or a group conversation (groupConversationId).
    public AgentRunRecorder(
        Guid runId, Guid tenantId, Guid? sessionId, Guid agentId, Guid userId, Guid modelId,
        string? policyVersion, string correlationId, IReadOnlyList<Guid>? ontologyPackVersionIds = null, Guid? groupConversationId = null)
    {
        if ((sessionId is null) == (groupConversationId is null))
            throw new ArgumentException("A run belongs to exactly one chat thread or group conversation.");
        Run = new AgentRunEntity
        {
            Id = runId,
            TenantId = tenantId,
            SessionId = sessionId,
            GroupConversationId = groupConversationId,
            AgentId = agentId,
            UserId = userId,
            AiModelDeploymentId = modelId,
            Status = AgentRunStatus.Running,
            PolicyVersion = policyVersion is null ? null : Bound(policyVersion, AgentRunFieldLimits.PolicyVersion),
            OntologyPackVersionIds = ontologyPackVersionIds?.ToList() ?? [],
            CorrelationId = Bound(correlationId, AgentRunFieldLimits.CorrelationId),
            StartedAt = DateTime.UtcNow
        };
    }

    public AgentRunEntity Run { get; }

    // Returns the reasoning step the text belongs to; a new step starts after any other event.
    public AgentRunStepEntity AppendReasoning(string text)
    {
        if (_reasoning is null)
        {
            _reasoning = AddStep(AgentRunStepKind.Reasoning, ReasoningStepName, "", null);
            _reasoningText.Clear();
        }
        if (_reasoningText.Length < AgentRunFieldLimits.Payload)
            _reasoningText.Append(text);
        _reasoning.Output = Bound(_reasoningText.ToString(), AgentRunFieldLimits.Payload);
        return _reasoning;
    }

    // Closes the open reasoning step, if any. Returns true when something changed.
    public bool EndReasoning()
    {
        if (_reasoning is null) return false;
        _reasoning.Status = AgentRunStepStatus.Succeeded;
        _reasoning.CompletedAt = DateTime.UtcNow;
        _reasoning = null;
        return true;
    }

    public void MarkFirstOutput() => Run.FirstOutputAt ??= DateTime.UtcNow;

    public AgentRunStepEntity StartTool(AgentRunToolStarted started)
    {
        EndReasoning();
        var step = AddStep(AgentRunStepKind.ToolCall, started.Description.ApiName, started.Description.InputSummary,
            started.Call.Id, started.StepId);
        step.Input = Bound(started.Call.Arguments, AgentRunFieldLimits.Payload);
        _toolSteps[started.StepId] = step;
        return step;
    }

    public AgentRunStepEntity CompleteTool(AgentRunToolCompleted completed)
    {
        var step = _toolSteps[completed.StepId];
        var result = completed.Invocation.Result;
        step.Name = Bound(completed.Invocation.ApiName, AgentRunFieldLimits.StepName);
        if (completed.Invocation.InputSummary.Length > 0)
            step.InputSummary = Bound(completed.Invocation.InputSummary, AgentRunFieldLimits.InputSummary);
        if (completed.Invocation.Input is { } input) step.Input = Bound(input, AgentRunFieldLimits.Payload);
        step.Status = result.Succeeded ? AgentRunStepStatus.Succeeded : AgentRunStepStatus.Failed;
        step.Output = Bound(result.Output ?? result.ModelContent, AgentRunFieldLimits.Payload);
        step.ErrorCode = result.ErrorCode is null ? null : Bound(result.ErrorCode, AgentRunFieldLimits.ErrorCode);
        step.CompletedAt = step.StartedAt + completed.Duration;
        return step;
    }

    public void Complete(Guid assistantMessageId, AgentRunCompleted completed, IReadOnlyList<OntologyCitation> citations)
    {
        Run.AssistantMessageId = assistantMessageId;
        Finish(completed, citations);
    }

    // A group member's reply: the run points at the member's message in the conversation.
    public void CompleteInGroup(Guid groupMessageId, AgentRunCompleted completed, IReadOnlyList<OntologyCitation> citations)
    {
        Run.GroupMessageId = groupMessageId;
        Finish(completed, citations);
    }

    private void Finish(AgentRunCompleted completed, IReadOnlyList<OntologyCitation> citations)
    {
        EndReasoning();
        Run.Status = AgentRunStatus.Completed;
        Run.ModelCallCount = completed.ModelCalls;
        Run.InputTokenCount = completed.InputTokens;
        Run.OutputTokenCount = completed.OutputTokens;
        Run.Citations = citations.Count == 0 ? null : JsonSerializer.SerializeToDocument(
            citations.Take(AgentRunFieldLimits.MaxCitations).Select(citation => new
            {
                marker = citation.Marker,
                knowledgeFileId = citation.KnowledgeFileId,
                fileName = citation.FileName,
                quote = citation.Quote,
                kind = citation.Kind,
                objectType = citation.ObjectType,
                objectKey = citation.ObjectKey,
                packId = citation.PackId,
                url = citation.Url
            }));
        Run.CompletedAt = DateTime.UtcNow;
    }

    public void Fail(AgentRunFailed failed)
    {
        Close(failed.Status, failed.ErrorCode);
        Run.ModelCallCount = failed.ModelCalls;
        Run.InputTokenCount = failed.InputTokens;
        Run.OutputTokenCount = failed.OutputTokens;
    }

    // Stop, disconnect, or an unexpected failure: unfinished steps are marked, never left Running.
    public void Close(AgentRunStatus status, string? errorCode)
    {
        var now = DateTime.UtcNow;
        var stepStatus = status == AgentRunStatus.Cancelled ? AgentRunStepStatus.Cancelled : AgentRunStepStatus.Failed;
        foreach (var step in Run.Steps.Where(step => step.Status == AgentRunStepStatus.Running))
        {
            step.Status = step.Kind == AgentRunStepKind.Reasoning ? AgentRunStepStatus.Succeeded : stepStatus;
            step.CompletedAt = now;
        }
        _reasoning = null;
        Run.Status = status;
        Run.ErrorCode = errorCode is null ? null : Bound(errorCode, AgentRunFieldLimits.ErrorCode);
        Run.CompletedAt = now;
    }

    private AgentRunStepEntity AddStep(
        AgentRunStepKind kind, string name, string inputSummary, string? providerCallId, Guid? id = null)
    {
        var step = new AgentRunStepEntity
        {
            Id = id ?? Guid.CreateVersion7(),
            TenantId = Run.TenantId,
            RunId = Run.Id,
            Sequence = Run.Steps.Count + 1,
            Kind = kind,
            Name = Bound(name, AgentRunFieldLimits.StepName),
            InputSummary = Bound(inputSummary, AgentRunFieldLimits.InputSummary),
            ProviderCallId = providerCallId is null ? null : Bound(providerCallId, AgentRunFieldLimits.ProviderCallId),
            Status = AgentRunStepStatus.Running,
            StartedAt = DateTime.UtcNow
        };
        Run.Steps.Add(step);
        return step;
    }

    private static string Bound(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 1), "…");
}
