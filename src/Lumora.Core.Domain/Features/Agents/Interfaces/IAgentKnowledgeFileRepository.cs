using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentKnowledgeFileRepository : IRepository<AgentKnowledgeFileEntity>
{
    Task<AgentKnowledgeFileEntity?> GetByIdForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default);

    // Whether the agent already has a live knowledge entry for this file.
    Task<bool> ExistsForFileAsync(Guid tenantId, Guid agentId, Guid fileId, CancellationToken cancellationToken);

    Task<AgentKnowledgeFileEntity?> GetByIdForTenantAndAgentAsync(
        Guid id,
        Guid tenantId,
        Guid agentId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentKnowledgeFileEntity>> ListByTenantAndAgentAsync(
        Guid tenantId,
        Guid agentId,
        CancellationToken cancellationToken = default);

    // Read-only; only files of this agent in this tenant, so provider IDs from another agent never resolve.
    Task<IReadOnlyList<AgentKnowledgeFileEntity>> ListByProviderFileIdsAsync(
        Guid tenantId,
        Guid agentId,
        IReadOnlyCollection<string> providerFileIds,
        CancellationToken cancellationToken = default);
}