using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Queries;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAiModelDeploymentQueryService
{
    Task<Result<IReadOnlyList<AiModelDeploymentResponse>>> ListAsync(
        GetAiModelDeploymentsQuery query,
        CancellationToken cancellationToken);

    Task<Result<AiModelDeploymentResponse>> GetByIdAsync(
        GetAiModelDeploymentByIdQuery query,
        CancellationToken cancellationToken);
}
