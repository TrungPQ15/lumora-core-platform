namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record UploadAgentKnowledgeFileCommand(
    Guid TenantId,
    Guid AgentId,
    Guid UploadedByUserId,
    string FileName,
    string ContentType,
    long SizeInBytes,
    Stream? Content,
    string? ChecksumSha256);