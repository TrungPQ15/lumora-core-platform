using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>The platform's plugin catalog (Phase 22).</summary>
public interface IAgentPluginCatalogRepository
{
    Task<IReadOnlyList<AgentPluginCatalogEntryEntity>> ListAsync(bool enabledOnly, CancellationToken cancellationToken);
    Task<AgentPluginCatalogEntryEntity?> GetAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> KeyExistsAsync(string key, Guid? exceptId, CancellationToken cancellationToken);
    void Add(AgentPluginCatalogEntryEntity entry);
    void Remove(AgentPluginCatalogEntryEntity entry);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
