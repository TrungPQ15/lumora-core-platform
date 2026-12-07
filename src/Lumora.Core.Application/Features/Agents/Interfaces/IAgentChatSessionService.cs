using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentChatSessionService
{
    Task<Result<AgentChatSessionResponse>> UpdateAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId,
        UpdateChatSessionRequest request, CancellationToken cancellationToken);
    Task<Result<bool>> DeleteAsync(Guid tenantId, Guid userId, Guid agentId, Guid sessionId, CancellationToken cancellationToken);
    Task<Result<int>> DeleteAllAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
}
