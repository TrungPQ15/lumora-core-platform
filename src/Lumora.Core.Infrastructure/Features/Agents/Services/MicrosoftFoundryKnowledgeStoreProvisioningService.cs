using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.AI.Platform.Foundry;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryKnowledgeStoreProvisioningService(
    IFoundryFileSearchClient fileSearchClient) : IAgentKnowledgeStoreProvisioningService
{
    public async Task<Result<AgentKnowledgeStoreProvisioningResult>> ProvisionKnowledgeStoreAsync(
        AgentKnowledgeStoreProvisioningRequest request, CancellationToken cancellationToken)
    {
        if (request.Provider != AgentProviderNames.MicrosoftFoundry)
            return Result<AgentKnowledgeStoreProvisioningResult>.Failure(AgentProviderProvisioningErrors.UnsupportedProvider);
        var result = await fileSearchClient.CreateVectorStoreAsync(
            $"lumora-agent-{request.AgentId:N}", cancellationToken);
        if (!result.IsSuccess || string.IsNullOrWhiteSpace(result.Value))
            return Result<AgentKnowledgeStoreProvisioningResult>.Failure(result.Error == "InvalidConfiguration"
                ? AgentProviderProvisioningErrors.InvalidConfiguration : AgentProviderProvisioningErrors.ProvisioningFailed);
        return Result<AgentKnowledgeStoreProvisioningResult>.Success(new(
            request.Provider, result.Value));
    }
}