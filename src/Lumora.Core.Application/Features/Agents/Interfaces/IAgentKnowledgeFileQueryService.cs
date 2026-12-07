using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentKnowledgeFileQueryService
{
    Task<Result<IReadOnlyList<AgentKnowledgeFileResponse>>> ListAsync(
        Guid agentId,
        Guid tenantId,
        CancellationToken cancellationToken);
}