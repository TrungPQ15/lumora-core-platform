using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentChatQueryService
{
    Task<Result<AgentChatSessionResponse>> GetSessionAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<AgentChatModelResponse>>> ListModelsAsync(
        Guid tenantId, Guid agentId, CancellationToken cancellationToken);

    Task<Result<AgentChatPageResponse<AgentChatSessionResponse>>> ListSessionsAsync(
        Guid tenantId, Guid userId, Guid agentId, string? cursor, int pageSize, CancellationToken cancellationToken);

    Task<Result<AgentChatPageResponse<AgentChatMessageResponse>>> ListMessagesAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, string? cursor, int pageSize,
        CancellationToken cancellationToken);

    // Only the owner of the session can read its runs; anything else is reported as not found.
    Task<Result<AgentChatRunResponse>> GetRunAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid sessionId, Guid runId, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<AgentListItemResponse>>> ListAvailableAsync(
        Guid tenantId,
        CancellationToken cancellationToken);
}