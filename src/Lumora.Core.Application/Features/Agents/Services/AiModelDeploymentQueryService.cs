using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AiModelDeploymentQueryService(
    IAiModelDeploymentRepository modelDeploymentRepository,
    IValidator<GetAiModelDeploymentByIdQuery> getByIdValidator) : IAiModelDeploymentQueryService
{
    public async Task<Result<IReadOnlyList<AiModelDeploymentResponse>>> ListAsync(
        GetAiModelDeploymentsQuery query,
        CancellationToken cancellationToken)
    {
        var deployments = await modelDeploymentRepository.ListFilteredAsync(
            query.Type,
            query.EnabledOnly,
            query.VisibleToAdminsOnly,
            cancellationToken);
        return Result<IReadOnlyList<AiModelDeploymentResponse>>.Success(
            deployments.Select(AiModelDeploymentMapper.Map).ToArray());
    }

    public async Task<Result<AiModelDeploymentResponse>> GetByIdAsync(
        GetAiModelDeploymentByIdQuery query,
        CancellationToken cancellationToken)
    {
        var validation = await getByIdValidator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AiModelDeploymentResponse>.Failure(AgentValidation.Error(validation));
        }

        var deployment = await modelDeploymentRepository.GetByIdAsync(
            query.Id,
            cancellationToken);
        return deployment is null
            ? Result<AiModelDeploymentResponse>.Failure(AiModelDeploymentErrors.NotFound)
            : Result<AiModelDeploymentResponse>.Success(AiModelDeploymentMapper.Map(deployment));
    }
}
