using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentChatProviderService
{
    Task<Result<AgentChatProviderResult>> SendMessageAsync(
        AgentChatProviderRequest request,
        CancellationToken cancellationToken);

    IAsyncEnumerable<AgentChatProviderStreamEvent> StreamMessageAsync(
        AgentChatProviderRequest request,
        CancellationToken cancellationToken);
}