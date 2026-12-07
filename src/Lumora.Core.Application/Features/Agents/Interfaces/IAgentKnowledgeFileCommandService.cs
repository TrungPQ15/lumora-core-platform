using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentKnowledgeFileCommandService
{
    Task<Result<AgentKnowledgeFileUploadResponse>> UploadAsync(
        UploadAgentKnowledgeFileCommand command,
        CancellationToken cancellationToken);

    // Adds a file the user attached in a chat with this agent to the agent's knowledge, without copying it (Phase 6).
    Task<Result<AgentKnowledgeFileUploadResponse>> PromoteChatAttachmentAsync(
        PromoteChatAttachmentCommand command,
        CancellationToken cancellationToken);
}