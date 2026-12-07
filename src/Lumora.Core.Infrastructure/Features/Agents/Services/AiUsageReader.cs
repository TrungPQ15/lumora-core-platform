using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class AiUsageReader(CoreDbContext context) : IAiUsageReader
{
    public async Task<AiUsageResponse> ReadAsync(
        Guid tenantId, AiUsageQuery query, CancellationToken cancellationToken)
    {
        var start = query.DateFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var end = query.DateTo.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var models = await context.AiUsageRecord.AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CreatedAt >= start && x.CreatedAt < end)
            .GroupBy(x => x.AiModelDeploymentId)
            .OrderBy(group => group.Key)
            .Select(group => new AiModelUsageResponse(
                group.Key, group.Count(),
                group.Sum(x => x.InputTokenCount ?? 0),
                group.Sum(x => x.OutputTokenCount ?? 0),
                group.Sum(x => x.EstimatedCostUsd ?? 0),
                group.Count(x => x.CostStatus == AiUsageCostStatus.Unpriced),
                group.Count(x => x.CostStatus == AiUsageCostStatus.UsageUnavailable)))
            .ToArrayAsync(cancellationToken);
        return new(query.DateFrom, query.DateTo, models);
    }
}
