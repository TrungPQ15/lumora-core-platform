namespace Lumora.Core.Application.Features.Agents.Messages;

public sealed record AiAgentFileIngestMessage
{
    public Guid JobId { get; init; }
    public Guid TenantId { get; init; }
    public Guid AgentId { get; init; }
    public Guid KnowledgeFileId { get; init; }
    public string BlobContainer { get; init; } = string.Empty;
    public string BlobName { get; init; } = string.Empty;
    public string? FileName { get; init; }
    public string? ContentType { get; init; }
    public long? SizeInBytes { get; init; }
    public string? ChecksumSha256 { get; init; }
    public int FileVersion { get; init; } = 1;
    public string? SourceType { get; init; }
    public Guid? RequestedByUserId { get; init; }
    public string? EmbeddingModel { get; init; }
    public string? VectorIndexName { get; init; }
    public DateTimeOffset RequestedAt { get; init; } = DateTimeOffset.UtcNow;
}