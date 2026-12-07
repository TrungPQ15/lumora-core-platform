using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentProviderBindingCommandService
{
    Task<Result<AgentProviderBindingResponse>> ProvisionAsync(
        ProvisionAgentCommand command,
        CancellationToken cancellationToken);
}