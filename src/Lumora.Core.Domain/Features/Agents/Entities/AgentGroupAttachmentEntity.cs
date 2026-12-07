using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>A user-uploaded file for group chat; drafts become attached when their message is sent.</summary>
public class AgentGroupAttachmentEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid GroupId { get; set; }
    public Guid? ConversationId { get; set; }
    public Guid? MessageId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    // The stored bytes: container, blob name, ETag and content hash live only on the file (Phase 7 contract step).
    public Guid FileId { get; set; }
    public FileEntity File { get; set; } = null!;
    public long SizeBytes { get; set; }
    public AgentChatAttachmentStatus Status { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UploadExpiresAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public bool CleanupPending { get; set; }
    public int CleanupAttempts { get; set; }
    // The copy staged with the provider for file analysis by group members (Phase 9, P9-D1); removed with the attachment.
    public string? ProviderFileId { get; set; }
    public DateTime? ProviderFileStagedAt { get; set; }
    public AgentGroupMessageEntity? Message { get; set; }
}
