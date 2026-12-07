namespace Lumora.Core.Application.Features.Agents.Commands;

public sealed record DeleteAgentKnowledgeFileCommand(Guid TenantId, Guid UserId, Guid AgentId, Guid KnowledgeFileId);
