using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class AgentChatMessageEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid SessionId { get; set; }
    public AgentChatMessageRole Role { get; set; }
    public string Content { get; set; } = string.Empty;
    public AgentChatMessageFormat Format { get; set; }
    // Phase 16: a plain message, an event that continued the session, or the agent's question.
    public AgentChatMessageKind Kind { get; set; } = AgentChatMessageKind.Message;
    public AgentChatStorageMode StorageMode { get; set; }
    public long Sequence { get; set; }
    public Guid? AiModelDeploymentId { get; set; }
    public long? InputTokenCount { get; set; }
    public long? OutputTokenCount { get; set; }
    public DateTime? DeletedAt { get; set; }
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    // The session owner's rating of an answer (Phase 17); managers see only counts (P17-D1).
    public AgentMessageFeedback? Feedback { get; set; }
    public DateTime? FeedbackAt { get; set; }

    public AgentChatSessionEntity Session { get; set; } = null!;
    public List<AgentChatAttachmentEntity> Attachments { get; set; } = [];
}