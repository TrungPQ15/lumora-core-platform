using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface ITenantRepository : IRepository<TenantEntity>
{
    Task<List<TenantEntity>> ListForManagementAsync(
        int page,
        int pageSize,
        string? searchTerm,
        CancellationToken cancellationToken);

    Task<int> CountForManagementAsync(
        string? searchTerm,
        CancellationToken cancellationToken);

    Task<Dictionary<Guid, int>> CountActiveMembersByTenantIdsAsync(
        IReadOnlyCollection<Guid> tenantIds,
        CancellationToken cancellationToken);

    Task<TenantEntity?> GetForManagementAsync(
        Guid tenantId,
        CancellationToken cancellationToken);

    Task<bool> SlugExistsAsync(
        string slug,
        Guid? exceptTenantId,
        CancellationToken cancellationToken);

    Task<bool> HostNameExistsAsync(
        string hostName,
        Guid? exceptDomainId,
        CancellationToken cancellationToken);

    void DeleteDomain(TenantDomainEntity domain);

    Task<TenantEntity?> GetActiveByHostNameAsync(
        string hostName,
        CancellationToken cancellationToken = default);
}