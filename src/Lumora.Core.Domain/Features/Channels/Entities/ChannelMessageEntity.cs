using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>One message of a channel conversation, in either direction, or a history note (System).</summary>
public sealed class ChannelMessageEntity
{
    public const int MaxTextLength = 4000;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ConversationId { get; set; }
    public ChannelMessageAuthor Author { get; set; }
    public ChannelMessageKind Kind { get; set; } = ChannelMessageKind.Text;
    public Guid? StaffUserId { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>The app's id of an incoming message, so a webhook delivered twice is stored once.</summary>
    public string? ExternalMessageId { get; set; }
    public ChannelDeliveryStatus Delivery { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
