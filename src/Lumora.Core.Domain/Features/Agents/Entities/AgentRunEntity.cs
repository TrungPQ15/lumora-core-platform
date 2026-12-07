using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// One agent reply: every model call and tool step between a user message and the assistant message. A run belongs to
// exactly one place: a direct chat thread (SessionId, its messages) or a group conversation (GroupConversationId, the
// member's message), enforced by a check constraint.
public class AgentRunEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid AgentId { get; set; }
    public Guid UserId { get; set; }
    public Guid? UserMessageId { get; set; }
    public Guid? AssistantMessageId { get; set; }
    // Group conversation runs (Phase 7 P6.3): the conversation and the member message the run produced.
    public Guid? GroupConversationId { get; set; }
    public Guid? GroupMessageId { get; set; }
    public Guid AiModelDeploymentId { get; set; }
    public AgentRunStatus Status { get; set; } = AgentRunStatus.Running;
    public string? PolicyVersion { get; set; }
    // The ontology pack version whose summary and operational spec the run received, if any.
    // Every ontology version the run read (Phase 25).
    public List<Guid> OntologyPackVersionIds { get; set; } = [];
    // The single version recorded before Phase 25; kept until a later migration drops the column.
    public Guid? LegacyOntologyPackVersionId { get; set; }
    public int ModelCallCount { get; set; }
    public long? InputTokenCount { get; set; }
    public long? OutputTokenCount { get; set; }
    public string? ErrorCode { get; set; }

    // Display-only citation map ([S1] -> knowledge file); never queried or filtered.
    public JsonDocument? Citations { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FirstOutputAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? DeletedAt { get; set; }

    public AgentChatSessionEntity? Session { get; set; }
    public List<AgentRunStepEntity> Steps { get; set; } = [];
}

// A reasoning summary or one tool call inside a run. Input and Output are bounded product data shown
// to the session owner; they are never written to application logs.
public class AgentRunStepEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid RunId { get; set; }
    public int Sequence { get; set; }
    public AgentRunStepKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ProviderCallId { get; set; }
    public AgentRunStepStatus Status { get; set; } = AgentRunStepStatus.Running;
    public string InputSummary { get; set; } = string.Empty;
    public string? Input { get; set; }
    public string? Output { get; set; }
    public string? ErrorCode { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }

    public AgentRunEntity Run { get; set; } = null!;
}
