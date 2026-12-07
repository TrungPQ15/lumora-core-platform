using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentPluginCatalogRepository(CoreDbContext context) : IAgentPluginCatalogRepository
{
    private DbSet<AgentPluginCatalogEntryEntity> Entries => context.Set<AgentPluginCatalogEntryEntity>();

    public async Task<IReadOnlyList<AgentPluginCatalogEntryEntity>> ListAsync(bool enabledOnly, CancellationToken cancellationToken) =>
        await Entries.AsNoTracking().Where(entry => !enabledOnly || entry.IsEnabled)
            .OrderBy(entry => entry.Category).ThenBy(entry => entry.Name).ThenBy(entry => entry.Id).ToListAsync(cancellationToken);

    public Task<AgentPluginCatalogEntryEntity?> GetAsync(Guid id, CancellationToken cancellationToken) =>
        Entries.AsTracking().FirstOrDefaultAsync(entry => entry.Id == id, cancellationToken);

    public Task<bool> KeyExistsAsync(string key, Guid? exceptId, CancellationToken cancellationToken) =>
        Entries.AnyAsync(entry => entry.Key == key && entry.Id != exceptId, cancellationToken);

    public void Add(AgentPluginCatalogEntryEntity entry) => Entries.Add(entry);

    public void Remove(AgentPluginCatalogEntryEntity entry) => Entries.Remove(entry);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
