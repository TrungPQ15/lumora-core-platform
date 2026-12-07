using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentFunctionMappingRepository
{
    Task<IReadOnlyList<AgentFunctionMappingEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<AgentFunctionMappingEntity?> GetAsync(Guid tenantId, string functionKey, CancellationToken cancellationToken);
    void Add(AgentFunctionMappingEntity mapping);
    void Remove(AgentFunctionMappingEntity mapping);
    /// <summary>Returns false when another administrator changed the same mapping concurrently.</summary>
    Task<bool> SaveChangesAsync(CancellationToken cancellationToken);
}
