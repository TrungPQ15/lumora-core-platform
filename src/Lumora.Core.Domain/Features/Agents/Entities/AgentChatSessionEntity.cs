using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AgentChatSessionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public AgentChatSessionStatus Status { get; set; }
    public AgentChatStorageMode StorageMode { get; set; }
    public string LastMessagePreview { get; set; } = string.Empty;
    public int MessageCount { get; set; }
    public long InputTokenCount { get; set; }
    public long OutputTokenCount { get; set; }
    public Guid? AiModelDeploymentId { get; set; }
    public DateTime? ArchivedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public JsonDocument? Metadata { get; set; }
    public string ProviderConversationId { get; set; } = string.Empty;
    // The values of the agent's inputs this session started with (Phase 16): a JSON object, input name -> value.
    public JsonDocument? Inputs { get; set; }
    // Phase 16 (Agent Stack): where the task stands, the tool call it waits on, who started it, the agent version it
    // pinned (null: the live agent), and the typed output it ended with.
    public AgentSessionState State { get; set; } = AgentSessionState.Idle;
    // While WaitingForInput: {"callId","question","results":[{"callId","content"}]} for the paused model turn.
    public JsonDocument? PendingCall { get; set; }
    public AgentSessionOrigin Origin { get; set; } = AgentSessionOrigin.Chat;
    public Guid? AgentVersionId { get; set; }
    public JsonDocument? Output { get; set; }
    public string ProviderAgentName { get; set; } = string.Empty;
    public string? ProviderAgentVersion { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public AgentEntity Agent { get; set; } = null!;
    public UserEntity User { get; set; } = null!;
    public List<AgentChatMessageEntity> Messages { get; set; } = [];
    public List<AgentChatAttachmentEntity> Attachments { get; set; } = [];
    public List<AgentRunEntity> Runs { get; set; } = [];
}