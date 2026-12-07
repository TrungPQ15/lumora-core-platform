using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>
/// One customer's conversation on a channel. <see cref="ReplyRequestedAt"/> marks a customer message the agent has not
/// answered yet; the reply worker claims the conversation with the lease (background work, no polling).
/// </summary>
public sealed class ChannelConversationEntity
{
    public const int MaxDisplayNameLength = 200;
    public const int MaxPreviewLength = 200;
    public const int MaxReasonLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ChannelId { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>The customer's id on the app (Telegram chat id, Messenger page-scoped id).</summary>
    public string ExternalUserId { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public ChannelConversationStatus Status { get; set; } = ChannelConversationStatus.Agent;
    public Guid? AssigneeUserId { get; set; }
    public string? HandoffReason { get; set; }
    public DateTime? HandoffAt { get; set; }
    public string LastMessagePreview { get; set; } = string.Empty;
    public ChannelMessageKind LastMessageKind { get; set; } = ChannelMessageKind.Text;
    public DateTime LastMessageAt { get; set; } = DateTime.UtcNow;
    /// <summary>The customer's last message: Messenger allows replies for 24 hours after it.</summary>
    public DateTime LastInboundAt { get; set; } = DateTime.UtcNow;
    /// <summary>True when the customer wrote after the last staff reply while a person handles it.</summary>
    public bool NeedsReply { get; set; }
    public DateTime? ReplyRequestedAt { get; set; }
    public int ReplyAttempts { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public AgentChannelEntity Channel { get; set; } = null!;
}
