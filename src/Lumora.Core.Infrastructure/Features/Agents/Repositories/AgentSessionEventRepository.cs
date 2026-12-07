using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Agents.Repositories;

public sealed class AgentSessionEventRepository(CoreDbContext context) : IAgentSessionEventRepository
{
    public async Task<long> GetLastSequenceAsync(Guid sessionId, CancellationToken cancellationToken) =>
        await context.AgentSessionEvent.Where(item => item.SessionId == sessionId)
            .Select(item => (long?)item.Sequence).MaxAsync(cancellationToken) ?? 0;

    public void Add(AgentSessionEventEntity entity) => context.AgentSessionEvent.Add(entity);

    public async Task<IReadOnlyList<AgentSessionEventEntity>> ListAsync(Guid tenantId, Guid sessionId, int limit,
        CancellationToken cancellationToken) =>
        await context.AgentSessionEvent.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.SessionId == sessionId)
            .OrderBy(item => item.Sequence).Take(limit).ToListAsync(cancellationToken);
}
