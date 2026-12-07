using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Tests;

/// <summary>In-memory billing catalog with the same semantics as the EF repository.</summary>
internal sealed class FakeBillingCatalog : IBillingCatalogRepository
{
    // Pro at $50 a month without period discounts keeps the earlier single-plan prices: 50, 300 and 600.
    public BillingSettingsEntity Settings { get; set; } = new()
    {
        OneMonthPrice = 50m,
        SixMonthsPrice = 300m,
        OneYearPrice = 600m,
        TrialDays = 7,
        ProMonthlyPrice = 50m,
        SixMonthsDiscountPercent = 0,
        OneYearDiscountPercent = 0
    };
    public Dictionary<Guid, TenantBillingSettingsEntity> TenantSettings { get; } = [];
    public List<BillingPromotionEntity> Promotions { get; } = [];
    public List<BillingPromotionRedemptionEntity> Redemptions { get; } = [];
    public List<Guid> Locks { get; } = [];

    public BillingPromotionEntity AddCampaign(int percent, BillingPromotionPlans plans = BillingPromotionPlans.All,
        int? max = null, string name = "Campaign")
    {
        var promotion = new BillingPromotionEntity
        {
            Kind = BillingPromotionKind.Campaign,
            Name = name,
            DiscountPercent = percent,
            Plans = plans,
            StartsAt = DateTimeOffset.UtcNow.AddDays(-1),
            EndsAt = DateTimeOffset.UtcNow.AddDays(1),
            MaxRedemptions = max
        };
        Promotions.Add(promotion);
        return promotion;
    }

    public BillingPromotionEntity AddCoupon(string code, int percent,
        BillingPromotionPlans plans = BillingPromotionPlans.All, int? max = null)
    {
        var promotion = new BillingPromotionEntity
        {
            Kind = BillingPromotionKind.Coupon,
            Name = code,
            Code = code,
            DiscountPercent = percent,
            Plans = plans,
            StartsAt = DateTimeOffset.UtcNow.AddDays(-1),
            MaxRedemptions = max
        };
        Promotions.Add(promotion);
        return promotion;
    }

    public Task<BillingSettingsEntity?> GetPlatformSettingsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<BillingSettingsEntity?>(Settings);

    public Task<TenantBillingSettingsEntity?> GetTenantSettingsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantSettings.GetValueOrDefault(tenantId));

    public Task AddTenantSettingsAsync(TenantBillingSettingsEntity settings, CancellationToken cancellationToken)
    {
        TenantSettings[settings.TenantId] = settings;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteTenantSettingsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(TenantSettings.Remove(tenantId));

    public Task<bool> TryUpdateSettingsAsync(BillingCatalogSettings settings, int expectedVersion,
        CancellationToken cancellationToken)
    {
        BillingCatalogSettings? stored = settings switch
        {
            TenantBillingSettingsEntity own => TenantSettings.GetValueOrDefault(own.TenantId),
            _ => Settings
        };
        if (stored is null || stored.Version != expectedVersion) return Task.FromResult(false);
        if (settings is TenantBillingSettingsEntity tenant) TenantSettings[tenant.TenantId] = tenant;
        else Settings = (BillingSettingsEntity)settings;
        settings.Version = expectedVersion + 1;
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<BillingPromotionEntity>> ListLiveCampaignsAsync(Guid? ownerTenantId, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BillingPromotionEntity>>(Promotions
            .Where(value => value.TenantId == ownerTenantId && value.Kind == BillingPromotionKind.Campaign &&
                value.IsLive(now)).ToList());

    public Task<BillingPromotionEntity?> GetCouponByCodeAsync(string normalizedCode,
        CancellationToken cancellationToken) =>
        Task.FromResult(Promotions.SingleOrDefault(value =>
            value.Kind == BillingPromotionKind.Coupon && value.Code == normalizedCode));

    public Task<IReadOnlyList<BillingPromotionEntity>> ListPromotionsAsync(Guid? ownerTenantId, BillingPromotionKind? kind,
        CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BillingPromotionEntity>>(Promotions
            .Where(value => value.TenantId == ownerTenantId && (kind == null || value.Kind == kind)).ToList());

    public Task<BillingPromotionEntity?> GetPromotionAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Promotions.SingleOrDefault(value => value.Id == id));

    public Task<bool> CodeExistsAsync(string normalizedCode, CancellationToken cancellationToken) =>
        Task.FromResult(Promotions.Any(value => value.Code == normalizedCode));

    public Task AddPromotionAsync(BillingPromotionEntity promotion, CancellationToken cancellationToken)
    {
        Promotions.Add(promotion);
        return Task.CompletedTask;
    }

    public Task<bool> TryUpdatePromotionAsync(BillingPromotionEntity promotion, int expectedVersion,
        CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<bool> TryDeletePromotionAsync(Guid id, int expectedVersion, CancellationToken cancellationToken) =>
        Task.FromResult(Promotions.RemoveAll(value => value.Id == id && value.Version == expectedVersion &&
            Redemptions.All(redemption => redemption.PromotionId != id)) == 1);

    public Task<IReadOnlyDictionary<Guid, int>> CountUsesAsync(IReadOnlyCollection<Guid> promotionIds,
        DateTimeOffset now, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(Redemptions
            .Where(value => promotionIds.Contains(value.PromotionId) &&
                (value.Status == BillingRedemptionStatus.Redeemed ||
                 (value.Status == BillingRedemptionStatus.Pending && value.ExpiresAt > now)))
            .GroupBy(value => value.PromotionId).ToDictionary(group => group.Key, group => group.Count()));

    public Task LockPromotionAsync(Guid promotionId, CancellationToken cancellationToken)
    {
        Locks.Add(promotionId);
        return Task.CompletedTask;
    }

    public Task<bool> HasRedeemedAsync(Guid promotionId, Guid userId, CancellationToken cancellationToken) =>
        Task.FromResult(Redemptions.Any(value => value.PromotionId == promotionId && value.UserId == userId &&
            value.Status == BillingRedemptionStatus.Redeemed));

    public Task<bool> HasAnyRedemptionAsync(Guid promotionId, CancellationToken cancellationToken) =>
        Task.FromResult(Redemptions.Any(value => value.PromotionId == promotionId));

    public Task AddRedemptionAsync(BillingPromotionRedemptionEntity redemption, CancellationToken cancellationToken)
    {
        Redemptions.Add(redemption);
        return Task.CompletedTask;
    }

    public Task ReleasePendingAsync(Guid userId, CancellationToken cancellationToken)
    {
        foreach (var value in Redemptions.Where(value =>
            value.UserId == userId && value.Status == BillingRedemptionStatus.Pending))
            value.Status = BillingRedemptionStatus.Released;
        return Task.CompletedTask;
    }

    public Task<BillingPromotionRedemptionEntity?> GetRedemptionAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(Redemptions.SingleOrDefault(value => value.Id == id));

    public Task MarkRedeemedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (Redemptions.SingleOrDefault(value => value.Id == id) is { } redemption &&
            redemption.Status != BillingRedemptionStatus.Redeemed)
        {
            redemption.Status = BillingRedemptionStatus.Redeemed;
            redemption.RedeemedAt = now;
        }
        return Task.CompletedTask;
    }
}
