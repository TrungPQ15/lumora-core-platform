using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentFunctionMappingRepository(CoreDbContext context) : IAgentFunctionMappingRepository
{
    public async Task<IReadOnlyList<AgentFunctionMappingEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.Set<AgentFunctionMappingEntity>().AsNoTracking()
            .Where(mapping => mapping.TenantId == tenantId)
            .OrderBy(mapping => mapping.FunctionKey)
            .ToListAsync(cancellationToken);

    public Task<AgentFunctionMappingEntity?> GetAsync(Guid tenantId, string functionKey, CancellationToken cancellationToken) =>
        context.Set<AgentFunctionMappingEntity>().AsTracking()
            .SingleOrDefaultAsync(mapping => mapping.TenantId == tenantId && mapping.FunctionKey == functionKey, cancellationToken);

    public void Add(AgentFunctionMappingEntity mapping) => context.Set<AgentFunctionMappingEntity>().Add(mapping);

    public void Remove(AgentFunctionMappingEntity mapping) => context.Set<AgentFunctionMappingEntity>().Remove(mapping);

    public async Task<bool> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            return false;
        }
        catch (DbUpdateException exception) when (exception.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            return false;
        }
    }
}
