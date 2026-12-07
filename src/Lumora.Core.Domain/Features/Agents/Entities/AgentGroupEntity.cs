namespace Lumora.Core.Domain.Entities;

/// <summary>A user-owned team of agents with one coordinator; conversations are stored separately from direct chat.</summary>
public class AgentGroupEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public Guid CoordinatorAgentId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }

    public List<AgentGroupMemberEntity> Members { get; set; } = [];
}

public class AgentGroupMemberEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid GroupId { get; set; }
    public Guid AgentId { get; set; }
    public int SortOrder { get; set; }

    public AgentEntity Agent { get; set; } = null!;
}

public class AgentGroupConversationEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid GroupId { get; set; }
    public Guid UserId { get; set; }
    public string Title { get; set; } = string.Empty;
    public Enums.AgentChatSessionStatus Status { get; set; } = Enums.AgentChatSessionStatus.Active;
    public string LastMessagePreview { get; set; } = string.Empty;
    public int MessageCount { get; set; }
    public long LastSequence { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
}

public class AgentGroupMessageEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ConversationId { get; set; }
    public long Sequence { get; set; }
    public Enums.AgentGroupMessageSender Sender { get; set; }
    public Guid? AgentId { get; set; }
    public string? AgentName { get; set; }
    public Enums.AgentGroupMessageKind Kind { get; set; }
    public Guid? TargetAgentId { get; set; }
    public Guid? RunId { get; set; }
    public string Content { get; set; } = string.Empty;
    public Guid? AiModelDeploymentId { get; set; }
    public long? InputTokenCount { get; set; }
    public long? OutputTokenCount { get; set; }
    public Guid? ClientRequestId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
    public List<AgentGroupAttachmentEntity> Attachments { get; set; } = [];
}

/// <summary>Durable orchestration state; a background worker advances it one provider call at a time.</summary>
public class AgentGroupRunEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid GroupId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid UserId { get; set; }
    public Enums.AgentGroupRunStatus Status { get; set; } = Enums.AgentGroupRunStatus.Queued;
    public Enums.AgentGroupRunStep Step { get; set; }
    public Guid? TargetAgentId { get; set; }
    public Guid? NextAgentId { get; set; }
    public string? NextTask { get; set; }
    /// <summary>Members of the current coordinator-opened discussion in speaking order; empty outside a discussion.</summary>
    public List<Guid> DiscussionAgentIds { get; set; } = [];
    public List<Guid> AllowedAgentIds { get; set; } = [];
    public List<string> AssignmentKeys { get; set; } = [];
    public long LastHandledUserSequence { get; set; }
    public int RepairCount { get; set; }
    public int StepCount { get; set; }
    public bool StopRequested { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public Guid? ActiveAgentId { get; set; }
    public string? PartialContent { get; set; }
    public string? ErrorCode { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
}

/// <summary>Each agent keeps its own provider conversation per group conversation, rotated to bound its context.</summary>
public class AgentGroupParticipantEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ConversationId { get; set; }
    public Guid AgentId { get; set; }
    public string? ProviderConversationId { get; set; }
    public long StartSequence { get; set; }
    public long LastSeenSequence { get; set; }
    public int CallCount { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
