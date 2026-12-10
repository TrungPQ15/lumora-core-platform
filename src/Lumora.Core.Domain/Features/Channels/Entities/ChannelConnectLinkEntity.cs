namespace Lumora.Core.Domain.Entities;

/// <summary>
/// A link an admin sends to a customer so they connect their own Facebook Page to an agent (2026-12-10). Only the SHA-256
/// of its token is stored. One use, revocable, at most one active per agent; marked used only when a Page is connected.
/// </summary>
public sealed class ChannelConnectLinkEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    /// <summary>The admin who made the link; the channel is theirs (its owner) and they are told when it is used.</summary>
    public Guid CreatedByUserId { get; set; }
    /// <summary>Lowercase hex SHA-256 of the token.</summary>
    public string TokenHash { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    /// <summary>The channel the link connected or reconnected.</summary>
    public Guid? ChannelId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
