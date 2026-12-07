using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record AgentKnowledgeFileResponse(
    Guid Id,
    Guid AgentId,
    string FileName,
    string ContentType,
    long SizeInBytes,
    KnowledgeFileStatus Status,
    DateTime UploadedAt,
    DateTime? IndexedAt,
    string? ErrorMessage);