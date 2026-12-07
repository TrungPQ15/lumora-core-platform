using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>
/// Prices, trial offer, promotions and their redemptions. Settings and promotions belong to the platform
/// (<c>ownerTenantId</c> null) or to one tenant that keeps its own.
/// </summary>
public interface IBillingCatalogRepository
{
    Task<BillingSettingsEntity?> GetPlatformSettingsAsync(CancellationToken cancellationToken);
    Task<TenantBillingSettingsEntity?> GetTenantSettingsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task AddTenantSettingsAsync(TenantBillingSettingsEntity settings, CancellationToken cancellationToken);
    /// <summary>Removes a tenant's own settings, so it uses the platform's again; false when it had none.</summary>
    Task<bool> DeleteTenantSettingsAsync(Guid tenantId, CancellationToken cancellationToken);
    /// <summary>Saves the platform's or a tenant's settings when their version is still <paramref name="expectedVersion"/>.</summary>
    Task<bool> TryUpdateSettingsAsync(BillingCatalogSettings settings, int expectedVersion,
        CancellationToken cancellationToken);

    /// <summary>Active campaigns of the owner whose window contains <paramref name="now"/>.</summary>
    Task<IReadOnlyList<BillingPromotionEntity>> ListLiveCampaignsAsync(Guid? ownerTenantId, DateTimeOffset now,
        CancellationToken cancellationToken);
    Task<BillingPromotionEntity?> GetCouponByCodeAsync(string normalizedCode, CancellationToken cancellationToken);
    Task<IReadOnlyList<BillingPromotionEntity>> ListPromotionsAsync(Guid? ownerTenantId, BillingPromotionKind? kind,
        CancellationToken cancellationToken);
    Task<BillingPromotionEntity?> GetPromotionAsync(Guid id, CancellationToken cancellationToken);
    Task<bool> CodeExistsAsync(string normalizedCode, CancellationToken cancellationToken);
    Task AddPromotionAsync(BillingPromotionEntity promotion, CancellationToken cancellationToken);
    Task<bool> TryUpdatePromotionAsync(BillingPromotionEntity promotion, int expectedVersion,
        CancellationToken cancellationToken);
    Task<bool> TryDeletePromotionAsync(Guid id, int expectedVersion, CancellationToken cancellationToken);

    /// <summary>Redeemed uses plus pending reservations that have not expired, per promotion.</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountUsesAsync(IReadOnlyCollection<Guid> promotionIds,
        DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Transaction-scoped lock that serializes redemption-cap checks of one promotion.</summary>
    Task LockPromotionAsync(Guid promotionId, CancellationToken cancellationToken);
    Task<bool> HasRedeemedAsync(Guid promotionId, Guid userId, CancellationToken cancellationToken);
    Task<bool> HasAnyRedemptionAsync(Guid promotionId, CancellationToken cancellationToken);
    Task AddRedemptionAsync(BillingPromotionRedemptionEntity redemption, CancellationToken cancellationToken);
    /// <summary>Releases every pending reservation of a user, for example when a checkout is replaced.</summary>
    Task ReleasePendingAsync(Guid userId, CancellationToken cancellationToken);
    Task<BillingPromotionRedemptionEntity?> GetRedemptionAsync(Guid id, CancellationToken cancellationToken);
    Task MarkRedeemedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);
}
