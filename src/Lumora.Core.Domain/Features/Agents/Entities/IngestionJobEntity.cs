using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class IngestionJobEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid AgentId { get; set; }
    public Guid KnowledgeFileId { get; set; }
    public IngestionJobType JobType { get; set; }
    public IngestionJobStatus Status { get; set; } = IngestionJobStatus.Queued;
    public int AttemptCount { get; set; }
    public string? ErrorMessage { get; set; }
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }

    public TenantEntity Tenant { get; set; } = null!;
    public AgentEntity Agent { get; set; } = null!;
    public AgentKnowledgeFileEntity KnowledgeFile { get; set; } = null!;
}