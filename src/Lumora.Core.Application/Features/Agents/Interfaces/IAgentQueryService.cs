using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Queries;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentQueryService
{
    Task<Result<AgentResponse>> GetByIdAsync(GetAgentByIdQuery query, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<AgentListItemResponse>>> ListAsync(GetAgentsQuery query, CancellationToken cancellationToken);
}