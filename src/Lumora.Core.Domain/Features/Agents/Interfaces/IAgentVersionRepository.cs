using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

// Published agent versions (Phase 16).
public interface IAgentVersionRepository
{
    Task<AgentVersionEntity?> GetLatestAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken);
    Task<AgentVersionEntity?> GetAsync(Guid tenantId, Guid versionId, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, int>> GetLatestNumbersAsync(Guid tenantId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken);
    // Added to the unit of work; the caller saves.
    void Add(AgentVersionEntity version);
}
