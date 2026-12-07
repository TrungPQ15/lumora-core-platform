using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>A workspace's MCP connectors (Phase 18).</summary>
public interface IAgentConnectorRepository
{
    Task<IReadOnlyList<AgentConnectorEntity>> ListAsync(Guid tenantId, CancellationToken cancellationToken);
    /// <summary>Tracked for update.</summary>
    Task<AgentConnectorEntity?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    /// <summary>The enabled connectors among the IDs, untracked, in the order given.</summary>
    Task<IReadOnlyList<AgentConnectorEntity>> GetEnabledAsync(Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken);
    Task<bool> LabelExistsAsync(Guid tenantId, string label, Guid? exceptId, CancellationToken cancellationToken);
    Task<int> CountAsync(Guid tenantId, CancellationToken cancellationToken);
    Task AddAsync(AgentConnectorEntity connector, CancellationToken cancellationToken);
    void Remove(AgentConnectorEntity connector);
    /// <summary>The person's "Always allow" choices in the workspace, untracked.</summary>
    Task<IReadOnlyList<AgentConnectorToolGrantEntity>> ListGrantsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
    /// <summary>Stages the grant unless the person already has it.</summary>
    Task AddGrantAsync(AgentConnectorToolGrantEntity grant, CancellationToken cancellationToken);
    /// <summary>Removes one of the person's grants; false when it is not theirs.</summary>
    Task<bool> RemoveGrantAsync(Guid tenantId, Guid userId, Guid grantId, CancellationToken cancellationToken);
    /// <summary>The person's sign-ins to plugins of the workspace, untracked (Phase 20).</summary>
    Task<IReadOnlyList<AgentConnectorUserTokenEntity>> ListUserTokensAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
    /// <summary>Tracked for update.</summary>
    Task<AgentConnectorUserTokenEntity?> GetUserTokenAsync(Guid userId, Guid connectorId, CancellationToken cancellationToken);
    Task AddUserTokenAsync(AgentConnectorUserTokenEntity token, CancellationToken cancellationToken);
    void RemoveUserToken(AgentConnectorUserTokenEntity token);
    /// <summary>Paths of the files bundled with the plugins' skills, by plugin and skill (Phase 21).</summary>
    Task<IReadOnlyList<(Guid ConnectorId, string SkillName, string Path)>> ListSkillFilePathsAsync(Guid tenantId,
        IReadOnlyCollection<Guid> connectorIds, CancellationToken cancellationToken);
    Task<AgentSkillFileEntity?> GetSkillFileAsync(Guid tenantId, Guid connectorId, string skillName, string path, CancellationToken cancellationToken);
    /// <summary>Replaces the plugin's bundled files (staged; saved with the plugin).</summary>
    Task ReplaceSkillFilesAsync(Guid tenantId, Guid connectorId, IReadOnlyList<AgentSkillFileEntity> files, CancellationToken cancellationToken);
    /// <summary>The person's own plugin choices in the workspace, untracked.</summary>
    Task<IReadOnlyList<AgentPersonPluginEntity>> ListPersonPluginsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
    /// <summary>Tracked for update.</summary>
    Task<AgentPersonPluginEntity?> GetPersonPluginAsync(Guid userId, Guid connectorId, CancellationToken cancellationToken);
    Task AddPersonPluginAsync(AgentPersonPluginEntity choice, CancellationToken cancellationToken);
    void RemovePersonPlugin(AgentPersonPluginEntity choice);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>What agents remember about each person (Phase 18).</summary>
public interface IAgentMemoryRepository
{
    /// <summary>The person's memories of the agent, oldest first.</summary>
    Task<IReadOnlyList<AgentMemoryEntity>> ListAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken);
    Task AddAsync(AgentMemoryEntity memory, CancellationToken cancellationToken);
    /// <summary>Deletes the person's memories of the agent with these IDs (all when null); returns how many.</summary>
    Task<int> DeleteAsync(Guid tenantId, Guid userId, Guid agentId, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
