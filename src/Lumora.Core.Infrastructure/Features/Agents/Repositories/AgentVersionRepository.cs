using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Agents.Repositories;

public sealed class AgentVersionRepository(CoreDbContext context) : IAgentVersionRepository
{
    public async Task<AgentVersionEntity?> GetLatestAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        await context.AgentVersion.AsNoTracking().Where(item => item.TenantId == tenantId && item.AgentId == agentId)
            .OrderByDescending(item => item.Number).FirstOrDefaultAsync(cancellationToken);

    public async Task<AgentVersionEntity?> GetAsync(Guid tenantId, Guid versionId, CancellationToken cancellationToken) =>
        await context.AgentVersion.AsNoTracking().FirstOrDefaultAsync(item => item.Id == versionId && item.TenantId == tenantId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, int>> GetLatestNumbersAsync(Guid tenantId, IReadOnlyCollection<Guid> agentIds,
        CancellationToken cancellationToken) =>
        await context.AgentVersion.AsNoTracking().Where(item => item.TenantId == tenantId && agentIds.Contains(item.AgentId))
            .GroupBy(item => item.AgentId).Select(group => new { group.Key, Number = group.Max(item => item.Number) })
            .ToDictionaryAsync(item => item.Key, item => item.Number, cancellationToken);

    public void Add(AgentVersionEntity version) => context.AgentVersion.Add(version);
}
