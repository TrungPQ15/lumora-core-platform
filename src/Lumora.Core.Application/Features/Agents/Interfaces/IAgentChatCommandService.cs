using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentChatCommandService
{
    Task<Result<AgentChatResponse>> SendMessageAsync(
        SendAgentChatMessageCommand command,
        CancellationToken cancellationToken);

    Task<Result<IAsyncEnumerable<AgentChatStreamEvent>>> StreamMessageAsync(
        SendAgentChatMessageCommand command,
        CancellationToken cancellationToken);
}