using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface ITenantUserRepository : IRepository<TenantUserEntity>
{
    Task<bool> IsActiveMemberAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Guid?> GetDefaultActiveTenantIdAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<List<TenantUserEntity>> ListActiveByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<TenantUserEntity?> GetByTenantAndUserAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<List<TenantUserEntity>> ListForTenantAsync(
        Guid tenantId,
        int page,
        int pageSize,
        string? searchTerm,
        CancellationToken cancellationToken);

    Task<int> CountForTenantAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken);

    /// <summary>The tenant's people for its Users page: invited, active and suspended (not removed), with their accounts.</summary>
    Task<List<TenantUserEntity>> ListMembersAsync(
        Guid tenantId,
        int page,
        int pageSize,
        string? searchTerm,
        CancellationToken cancellationToken);

    Task<int> CountMembersAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken);

    /// <summary>Active, verified accounts that are not members of the tenant (removed ones count as not members).</summary>
    Task<List<UserEntity>> ListMemberCandidatesAsync(
        Guid tenantId,
        string? searchTerm,
        int limit,
        CancellationToken cancellationToken);

    Task<List<TenantUserEntity>> ListByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<List<TenantUserEntity>> ListInvitedByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken);
}