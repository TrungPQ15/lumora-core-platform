using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>
/// A messaging account (a Telegram bot, a Facebook Page) whose customers one agent answers (2026-12-07). The agent runs
/// with the access of <see cref="OwnerUserId"/>, the person who connected it, and its model use counts on their plan.
/// </summary>
public sealed class AgentChannelEntity
{
    public const int MaxNameLength = 200;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public ChannelKind Kind { get; set; }
    /// <summary>The bot's @username or the Page's name, as the app reports it.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>The bot id or the Page id; one account is connected once in the whole platform.</summary>
    public string ExternalId { get; set; } = string.Empty;
    /// <summary>The bot token or the Page access token, protected with Data Protection; never returned.</summary>
    public string ProtectedToken { get; set; } = string.Empty;
    /// <summary>Telegram's secret_token, checked on every webhook call.</summary>
    public string WebhookSecret { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public Guid OwnerUserId { get; set; }
    /// <summary>Who is told when a conversation needs a person; null means everyone who can use the inbox.</summary>
    public Guid? HandoffDepartmentId { get; set; }
    public DateTime? LastEventAt { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public AgentEntity Agent { get; set; } = null!;
}
