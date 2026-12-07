using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentConnectorRepository(CoreDbContext context) : IAgentConnectorRepository
{
    private DbSet<AgentConnectorEntity> Connectors => context.Set<AgentConnectorEntity>();

    public async Task<IReadOnlyList<AgentConnectorEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await Connectors.AsNoTracking().Where(connector => connector.TenantId == tenantId)
            .OrderBy(connector => connector.Name).ThenBy(connector => connector.Id).ToListAsync(cancellationToken);

    public Task<AgentConnectorEntity?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        Connectors.AsTracking().FirstOrDefaultAsync(connector => connector.TenantId == tenantId && connector.Id == id, cancellationToken);

    public async Task<IReadOnlyList<AgentConnectorEntity>> GetEnabledAsync(Guid tenantId, IReadOnlyList<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];
        var rows = await Connectors.AsNoTracking()
            .Where(connector => connector.TenantId == tenantId && connector.IsEnabled && ids.Contains(connector.Id))
            .ToListAsync(cancellationToken);
        return ids.Distinct().Select(id => rows.FirstOrDefault(row => row.Id == id)).OfType<AgentConnectorEntity>().ToArray();
    }

    public Task<bool> LabelExistsAsync(Guid tenantId, string label, Guid? exceptId, CancellationToken cancellationToken) =>
        Connectors.AnyAsync(connector => connector.TenantId == tenantId && connector.Label == label && connector.Id != exceptId,
            cancellationToken);

    public Task<int> CountAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Connectors.CountAsync(connector => connector.TenantId == tenantId, cancellationToken);

    public async Task AddAsync(AgentConnectorEntity connector, CancellationToken cancellationToken) =>
        await Connectors.AddAsync(connector, cancellationToken);

    public void Remove(AgentConnectorEntity connector) => Connectors.Remove(connector);

    private DbSet<AgentConnectorToolGrantEntity> Grants => context.Set<AgentConnectorToolGrantEntity>();
    private DbSet<AgentConnectorUserTokenEntity> UserTokens => context.Set<AgentConnectorUserTokenEntity>();

    public async Task<IReadOnlyList<AgentConnectorUserTokenEntity>> ListUserTokensAsync(Guid tenantId, Guid userId,
        CancellationToken cancellationToken) =>
        await UserTokens.AsNoTracking().Where(token => token.TenantId == tenantId && token.UserId == userId).ToListAsync(cancellationToken);

    public Task<AgentConnectorUserTokenEntity?> GetUserTokenAsync(Guid userId, Guid connectorId, CancellationToken cancellationToken) =>
        UserTokens.AsTracking().FirstOrDefaultAsync(token => token.UserId == userId && token.ConnectorId == connectorId, cancellationToken);

    public async Task AddUserTokenAsync(AgentConnectorUserTokenEntity token, CancellationToken cancellationToken) =>
        await UserTokens.AddAsync(token, cancellationToken);

    public void RemoveUserToken(AgentConnectorUserTokenEntity token) => UserTokens.Remove(token);

    private DbSet<AgentSkillFileEntity> SkillFiles => context.Set<AgentSkillFileEntity>();

    public async Task<IReadOnlyList<(Guid ConnectorId, string SkillName, string Path)>> ListSkillFilePathsAsync(Guid tenantId,
        IReadOnlyCollection<Guid> connectorIds, CancellationToken cancellationToken)
    {
        if (connectorIds.Count == 0) return [];
        var rows = await SkillFiles.AsNoTracking()
            .Where(file => file.TenantId == tenantId && connectorIds.Contains(file.ConnectorId))
            .OrderBy(file => file.Path)
            .Select(file => new { file.ConnectorId, file.SkillName, file.Path })
            .ToListAsync(cancellationToken);
        return rows.Select(row => (row.ConnectorId, row.SkillName, row.Path)).ToArray();
    }

    public Task<AgentSkillFileEntity?> GetSkillFileAsync(Guid tenantId, Guid connectorId, string skillName, string path,
        CancellationToken cancellationToken) =>
        SkillFiles.AsNoTracking().FirstOrDefaultAsync(file => file.TenantId == tenantId && file.ConnectorId == connectorId &&
            file.SkillName == skillName && file.Path == path, cancellationToken);

    public async Task ReplaceSkillFilesAsync(Guid tenantId, Guid connectorId, IReadOnlyList<AgentSkillFileEntity> files,
        CancellationToken cancellationToken)
    {
        SkillFiles.RemoveRange(await SkillFiles.AsTracking()
            .Where(file => file.TenantId == tenantId && file.ConnectorId == connectorId).ToListAsync(cancellationToken));
        await SkillFiles.AddRangeAsync(files, cancellationToken);
    }

    public async Task<IReadOnlyList<AgentConnectorToolGrantEntity>> ListGrantsAsync(Guid tenantId, Guid userId,
        CancellationToken cancellationToken) =>
        await Grants.AsNoTracking().Where(grant => grant.TenantId == tenantId && grant.UserId == userId)
            .OrderBy(grant => grant.CreatedAt).ToListAsync(cancellationToken);

    public async Task AddGrantAsync(AgentConnectorToolGrantEntity grant, CancellationToken cancellationToken)
    {
        if (Grants.Local.Any(item => item.UserId == grant.UserId && item.ConnectorId == grant.ConnectorId && item.ToolName == grant.ToolName) ||
            await Grants.AnyAsync(item => item.UserId == grant.UserId && item.ConnectorId == grant.ConnectorId && item.ToolName == grant.ToolName,
                cancellationToken))
            return;
        await Grants.AddAsync(grant, cancellationToken);
    }

    public async Task<bool> RemoveGrantAsync(Guid tenantId, Guid userId, Guid grantId, CancellationToken cancellationToken)
    {
        var grant = await Grants.AsTracking()
            .FirstOrDefaultAsync(item => item.Id == grantId && item.TenantId == tenantId && item.UserId == userId, cancellationToken);
        if (grant is null) return false;
        Grants.Remove(grant);
        return true;
    }

    private DbSet<AgentPersonPluginEntity> PersonPlugins => context.Set<AgentPersonPluginEntity>();

    public async Task<IReadOnlyList<AgentPersonPluginEntity>> ListPersonPluginsAsync(Guid tenantId, Guid userId,
        CancellationToken cancellationToken) =>
        await PersonPlugins.AsNoTracking().Where(choice => choice.TenantId == tenantId && choice.UserId == userId)
            .OrderBy(choice => choice.UpdatedAt).ThenBy(choice => choice.Id).ToListAsync(cancellationToken);

    public Task<AgentPersonPluginEntity?> GetPersonPluginAsync(Guid userId, Guid connectorId, CancellationToken cancellationToken) =>
        PersonPlugins.AsTracking().FirstOrDefaultAsync(choice => choice.UserId == userId && choice.ConnectorId == connectorId,
            cancellationToken);

    public async Task AddPersonPluginAsync(AgentPersonPluginEntity choice, CancellationToken cancellationToken) =>
        await PersonPlugins.AddAsync(choice, cancellationToken);

    public void RemovePersonPlugin(AgentPersonPluginEntity choice) => PersonPlugins.Remove(choice);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}

public sealed class AgentMemoryRepository(CoreDbContext context) : IAgentMemoryRepository
{
    private DbSet<AgentMemoryEntity> Memories => context.Set<AgentMemoryEntity>();

    public async Task<IReadOnlyList<AgentMemoryEntity>> ListAsync(Guid tenantId, Guid userId, Guid agentId,
        CancellationToken cancellationToken) =>
        await Memories.AsNoTracking()
            .Where(memory => memory.TenantId == tenantId && memory.UserId == userId && memory.AgentId == agentId)
            .OrderBy(memory => memory.CreatedAt).ThenBy(memory => memory.Id).ToListAsync(cancellationToken);

    public async Task AddAsync(AgentMemoryEntity memory, CancellationToken cancellationToken) =>
        await Memories.AddAsync(memory, cancellationToken);

    public async Task<int> DeleteAsync(Guid tenantId, Guid userId, Guid agentId, IReadOnlyCollection<Guid>? ids,
        CancellationToken cancellationToken)
    {
        var rows = await Memories.AsTracking()
            .Where(memory => memory.TenantId == tenantId && memory.UserId == userId && memory.AgentId == agentId &&
                (ids == null || ids.Contains(memory.Id)))
            .ToListAsync(cancellationToken);
        Memories.RemoveRange(rows);
        return rows.Count;
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
