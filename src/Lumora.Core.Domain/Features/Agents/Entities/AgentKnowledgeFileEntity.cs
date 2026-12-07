
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class AgentKnowledgeFileEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    // Cleared when the uploader is deleted: the file stays with the agent.
    public Guid? UploadedByUserId { get; set; }
    // The stored bytes: container, blob name, ETag and content hash live only on the file (Phase 7 contract step).
    public Guid FileId { get; set; }
    public FileEntity File { get; set; } = null!;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeInBytes { get; set; }
    public int FileVersion { get; set; } = 1;
    public KnowledgeFileStatus Status { get; set; } = KnowledgeFileStatus.Uploaded;
    public string? ProviderFileId { get; set; }
    public string? ErrorMessage { get; set; }
    public System.Text.Json.JsonDocument? Metadata { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public DateTime? IndexedAt { get; set; }

    public AgentEntity Agent { get; set; } = null!;
    public UserEntity UploadedByUser { get; set; } = null!;
    public ICollection<IngestionJobEntity> IngestionJobs { get; set; } = new List<IngestionJobEntity>();
}