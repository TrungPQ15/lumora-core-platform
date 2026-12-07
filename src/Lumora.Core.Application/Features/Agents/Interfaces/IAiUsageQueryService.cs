using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAiUsageQueryService
{
    Task<Result<AiUsageResponse>> ReadAsync(
        Guid tenantId, Guid userId, AiUsageQuery query, CancellationToken cancellationToken);
}
