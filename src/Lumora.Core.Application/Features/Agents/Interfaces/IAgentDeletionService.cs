using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentDeletionService
{
    Task<Result> DeleteAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
}
