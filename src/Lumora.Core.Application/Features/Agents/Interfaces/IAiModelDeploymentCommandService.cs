using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAiModelDeploymentCommandService
{
    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken);
    Task<Result<AiModelDeploymentResponse>> CreateAsync(
        CreateAiModelDeploymentCommand command,
        CancellationToken cancellationToken);

    Task<Result<AiModelDeploymentResponse>> UpdateAsync(
        UpdateAiModelDeploymentCommand command,
        CancellationToken cancellationToken);

    Task<Result<AiModelDeploymentResponse>> EnableAsync(
        EnableAiModelDeploymentCommand command,
        CancellationToken cancellationToken);

    Task<Result<AiModelDeploymentResponse>> DisableAsync(
        DisableAiModelDeploymentCommand command,
        CancellationToken cancellationToken);
}
