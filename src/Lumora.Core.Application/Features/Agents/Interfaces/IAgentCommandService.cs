using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentCommandService
{
    Task<Result<AgentResponse>> CreateAsync(CreateAgentCommand command, CancellationToken cancellationToken);
    Task<Result<AgentResponse>> UpdateAsync(UpdateAgentCommand command, CancellationToken cancellationToken);
    Task<Result> ArchiveAsync(ArchiveAgentCommand command, CancellationToken cancellationToken);
    Task<Result<AgentResponse>> RestoreAsync(Guid id, Guid tenantId, CancellationToken cancellationToken);
    Task<Result<AgentResponse>> PublishAsync(PublishAgentCommand command, CancellationToken cancellationToken);
}