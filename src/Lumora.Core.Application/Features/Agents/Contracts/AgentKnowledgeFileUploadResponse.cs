using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record AgentKnowledgeFileUploadResponse(
    Guid AgentId,
    Guid KnowledgeFileId,
    Guid IngestionJobId,
    string FileName,
    KnowledgeFileStatus Status);