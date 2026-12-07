using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

// External resources owned by an agent that must be removed before its rows are deleted.
public sealed record AgentDeletionResources(
    IReadOnlyList<string> ProviderConversationIds,
    IReadOnlyList<string> ProviderFileIds,
    IReadOnlyList<string> ProviderVectorStoreIds,
    // Files the agent's attachments and knowledge use; released (bytes deleted) once the rows are gone.
    IReadOnlyList<Guid> FileIds);

public interface IAgentRepository
{
    Task AddAsync(AgentEntity agent, CancellationToken cancellationToken = default);

    void Update(AgentEntity agent);

    Task<AgentEntity?> GetByIdForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AgentEntity>> ListByTenantAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsByNameForTenantAsync(
        Guid tenantId,
        string name,
        Guid? exceptAgentId,
        CancellationToken cancellationToken = default);

    Task<AgentDeletionResources> GetDeletionResourcesAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default);

    // Agents (archived ones included) whose ontology scope is the pack.
    Task<int> CountUsingPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    Task<bool> HasRetainedHistoryAsync(Guid id, Guid tenantId, CancellationToken cancellationToken);

    // Deletes only unused configuration; retained history must never be removed.
    Task<bool> DeleteWithDependentsAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default);
}