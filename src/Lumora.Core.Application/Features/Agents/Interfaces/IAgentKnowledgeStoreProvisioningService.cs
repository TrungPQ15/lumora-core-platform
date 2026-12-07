using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentKnowledgeStoreProvisioningService
{
    Task<Result<AgentKnowledgeStoreProvisioningResult>> ProvisionKnowledgeStoreAsync(
        AgentKnowledgeStoreProvisioningRequest request,
        CancellationToken cancellationToken);
}