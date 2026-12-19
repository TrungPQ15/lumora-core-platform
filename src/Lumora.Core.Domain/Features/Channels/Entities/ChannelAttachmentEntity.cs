using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>
/// A photo or file of a channel conversation (2026-12-19), in either direction: sent by the customer, written by the
/// agent, or attached by a person in the inbox. The bytes are a <see cref="FileEntity"/>, like a chat attachment; a file
/// that could not be kept (a video, a voice note, too large) has no file and says why in <see cref="Status"/>.
/// </summary>
public sealed class ChannelAttachmentEntity
{
    public const int MaxFileNameLength = 200;
    public const int MaxContentTypeLength = 100;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid ConversationId { get; set; }
    /// <summary>The conversation's agent, so the agent finds a file it already staged for analysis.</summary>
    public Guid AgentId { get; set; }
    /// <summary>Null while a person's upload waits to be sent with a reply.</summary>
    public Guid? MessageId { get; set; }
    public Guid? FileId { get; set; }
    public FileEntity? File { get; set; }
    public string FileName { get; set; } = string.Empty;
    /// <summary>Empty when the app gave no type for a file that was not kept.</summary>
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public ChannelAttachmentStatus Status { get; set; }
    /// <summary>The person who attached it in the inbox; null for the customer's and the agent's files.</summary>
    public Guid? UploadedByUserId { get; set; }
    /// <summary>A person's upload must be verified before this.</summary>
    public DateTime? UploadExpiresAt { get; set; }
    /// <summary>The copy staged with the provider for files.analyze; deleted with the attachment.</summary>
    public string? ProviderFileId { get; set; }
    public DateTime? ProviderFileStagedAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
