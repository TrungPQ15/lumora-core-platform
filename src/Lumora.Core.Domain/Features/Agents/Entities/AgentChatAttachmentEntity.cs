using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AgentChatAttachmentEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid AgentId { get; set; }
    public Guid? SessionId { get; set; }
    public Guid? MessageId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    // The stored bytes: container, blob name, ETag and content hash live only on the file (Phase 7 contract step).
    public Guid FileId { get; set; }
    public FileEntity File { get; set; } = null!;
    // Provider file staged for code analysis; uploaded once and reused while the attachment exists.
    public string? ProviderFileId { get; set; }
    public DateTime? ProviderFileStagedAt { get; set; }
    public long SizeBytes { get; set; }
    public AgentChatAttachmentStatus Status { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UploadExpiresAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public bool CleanupPending { get; set; }
    public int CleanupAttempts { get; set; }
    public JsonDocument? Metadata { get; set; }
    public AgentChatSessionEntity? Session { get; set; }
    public AgentChatMessageEntity? Message { get; set; }
}
