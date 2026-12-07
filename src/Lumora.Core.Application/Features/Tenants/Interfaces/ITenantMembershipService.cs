using Lumora.Core.Application.Features.Tenants.Contracts;

namespace Lumora.Core.Application.Features.Tenants.Interfaces;

public interface ITenantMembershipService
{
    Task<bool> IsActiveMemberAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken);

    Task<Guid?> GetDefaultActiveTenantIdAsync(
        Guid userId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TenantMembershipResponse>> ListActiveByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken);
}