using Lumora.Core.Application.Features.Tenants.Contracts;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Domain.Constants;

namespace Lumora.Core.Application.Features.Tenants.Services;

public sealed class TenantMembershipService(
    ITenantUserRepository tenantUserRepository) : ITenantMembershipService
{
    public Task<bool> IsActiveMemberAsync(
        Guid tenantId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        return tenantUserRepository.IsActiveMemberAsync(
            tenantId,
            userId,
            cancellationToken);
    }

    public Task<Guid?> GetDefaultActiveTenantIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        return tenantUserRepository.GetDefaultActiveTenantIdAsync(
            userId,
            cancellationToken);
    }

    public async Task<IReadOnlyList<TenantMembershipResponse>> ListActiveByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var memberships = await tenantUserRepository.ListActiveByUserIdAsync(
            userId,
            cancellationToken);

        return memberships
            .Select(membership => new TenantMembershipResponse(
                membership.TenantId,
                membership.Tenant.Name,
                membership.Tenant.Slug,
                membership.Tenant.DisplayName,
                membership.Tenant.AccessMode,
                membership.Status,
                membership.IsDefault,
                TenantBranding.GetIconName(membership.Tenant.Metadata),
                Lumora.Core.Application.Features.Branding.BrandingImages.TenantLogoUrl(membership.TenantId, membership.Tenant.LogoBlobName)))
            .ToArray();
    }
}