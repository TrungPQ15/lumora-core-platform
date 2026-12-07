using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAgentProviderBindingRepository : IRepository<AgentProviderBindingEntity>
{
    Task<AgentProviderBindingEntity?> GetActiveForUpdateAsync(
        Guid agentId,
        Guid tenantId,
        string provider,
        CancellationToken cancellationToken = default);

    Task<AgentProviderBindingEntity?> GetActiveByAgentForTenantAsync(
        Guid agentId,
        Guid tenantId,
        string provider,
        CancellationToken cancellationToken = default);

    Task DeactivateExistingBindingsAsync(
        Guid agentId,
        Guid tenantId,
        string provider,
        CancellationToken cancellationToken = default);
}