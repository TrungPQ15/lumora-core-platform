using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAiUsageReader
{
    Task<AiUsageResponse> ReadAsync(Guid tenantId, AiUsageQuery query, CancellationToken cancellationToken);
}
