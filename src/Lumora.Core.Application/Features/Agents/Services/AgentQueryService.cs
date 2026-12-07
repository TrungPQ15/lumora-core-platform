using Lumora.Core.Domain.Constants;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Queries;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Application.Errors;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentQueryService(
    IAgentRepository agentRepository,
    IValidator<GetAgentByIdQuery> getByIdValidator,
    IValidator<GetAgentsQuery> listValidator,
    IAgentVersionRepository? versions = null) : IAgentQueryService
{
    public async Task<Result<AgentResponse>> GetByIdAsync(
        GetAgentByIdQuery query,
        CancellationToken cancellationToken)
    {
        var validation = await getByIdValidator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AgentResponse>.Failure(AgentValidation.Error(validation));
        }

        var agent = await agentRepository.GetByIdForTenantAsync(
            query.Id, query.TenantId, cancellationToken);
        return agent is null
            ? Result<AgentResponse>.Failure(AgentErrors.NotFound)
            : Result<AgentResponse>.Success(AgentCommandService.Map(agent));
    }

    public async Task<Result<IReadOnlyList<AgentListItemResponse>>> ListAsync(
        GetAgentsQuery query,
        CancellationToken cancellationToken)
    {
        var validation = await listValidator.ValidateAsync(query, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<IReadOnlyList<AgentListItemResponse>>.Failure(AgentValidation.Error(validation));
        }

        var agents = await agentRepository.ListByTenantAsync(
            query.TenantId, query.SearchTerm, cancellationToken);
        var latestVersions = versions is null ? new Dictionary<Guid, int>()
            : await versions.GetLatestNumbersAsync(query.TenantId, agents.Select(agent => agent.Id).ToArray(), cancellationToken);
        return Result<IReadOnlyList<AgentListItemResponse>>.Success(agents.Select(agent =>
            new AgentListItemResponse(
                agent.Id,
                agent.TenantId,
                agent.Name,
                agent.Description,
                agent.CategoryId,
                agent.Status,
                agent.IsPublished,
                agent.PublishedAt,
                agent.CreatedByUserId,
                agent.CreatedAt,
                agent.UpdatedAt,
                agent.ArchivedAt,
                agent.DeploymentModels
                    .Where(model => model.IsEnabled)
                    .OrderByDescending(model => model.IsDefault)
                    .Select(model => new AgentListDeploymentModelResponse(
                        model.AiModelDeploymentId,
                        model.AiModelDeployment?.DisplayName ?? string.Empty,
                        model.IsDefault))
                    .ToArray(),
                agent.Visibility,
                CategoryName: agent.Category?.Name,
                SessionInputs: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.Inputs,
                InitialMessage: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.InitialMessage,
                LatestVersionNumber: latestVersions.TryGetValue(agent.Id, out var number) ? number : null,
                InputPlaceholder: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.InputPlaceholder,
                StarterPrompts: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.StarterPrompts,
                UsesMemory: agent.OntologyFunctions.Any(function => function.FunctionApiName == OntologyFunctionApiNames.MemoryUpdate),
                PluginIds: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.Connectors,
                PersonalPlugins: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.PersonalPlugins ?? false,
                HideFunctionCalls: Sessions.AgentSessionSetupJson.Read(agent.SessionSetup)?.HideFunctionCalls ?? false)).ToArray());
    }
}