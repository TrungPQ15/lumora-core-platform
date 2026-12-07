using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class BillingCatalogRepository(CoreDbContext context) : IBillingCatalogRepository
{
    private IQueryable<BillingPromotionEntity> Promotions => context.Set<BillingPromotionEntity>();
    private IQueryable<BillingPromotionRedemptionEntity> Redemptions => context.Set<BillingPromotionRedemptionEntity>();

    public Task<BillingSettingsEntity?> GetPlatformSettingsAsync(CancellationToken cancellationToken) =>
        context.Set<BillingSettingsEntity>().AsNoTracking()
            .SingleOrDefaultAsync(value => value.Id == BillingSettingsEntity.SingletonId, cancellationToken);

    public Task<TenantBillingSettingsEntity?> GetTenantSettingsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        context.Set<TenantBillingSettingsEntity>().AsNoTracking()
            .SingleOrDefaultAsync(value => value.TenantId == tenantId, cancellationToken);

    public async Task AddTenantSettingsAsync(TenantBillingSettingsEntity settings, CancellationToken cancellationToken)
    {
        await context.Set<TenantBillingSettingsEntity>().AddAsync(settings, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteTenantSettingsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.Set<TenantBillingSettingsEntity>().Where(value => value.TenantId == tenantId)
            .ExecuteDeleteAsync(cancellationToken) == 1;

    public Task<bool> TryUpdateSettingsAsync(BillingCatalogSettings settings, int expectedVersion,
        CancellationToken cancellationToken) => settings switch
        {
            BillingSettingsEntity => UpdateAsync(context.Set<BillingSettingsEntity>()
                .Where(value => value.Id == BillingSettingsEntity.SingletonId), settings, expectedVersion, cancellationToken),
            TenantBillingSettingsEntity own => UpdateAsync(context.Set<TenantBillingSettingsEntity>()
                .Where(value => value.TenantId == own.TenantId), settings, expectedVersion, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(settings))
        };

    private static async Task<bool> UpdateAsync<T>(IQueryable<T> rows, BillingCatalogSettings settings, int expectedVersion,
        CancellationToken cancellationToken) where T : BillingCatalogSettings =>
        await rows.Where(value => value.Version == expectedVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.OneMonthPrice, settings.OneMonthPrice)
                .SetProperty(value => value.SixMonthsPrice, settings.SixMonthsPrice)
                .SetProperty(value => value.OneYearPrice, settings.OneYearPrice)
                .SetProperty(value => value.OneMonthEnabled, settings.OneMonthEnabled)
                .SetProperty(value => value.SixMonthsEnabled, settings.SixMonthsEnabled)
                .SetProperty(value => value.OneYearEnabled, settings.OneYearEnabled)
                .SetProperty(value => value.TrialEnabled, settings.TrialEnabled)
                .SetProperty(value => value.TrialDays, settings.TrialDays)
                .SetProperty(value => value.BankTransferEnabled, settings.BankTransferEnabled)
                .SetProperty(value => value.CardPaymentsEnabled, settings.CardPaymentsEnabled)
                .SetProperty(value => value.VndPerUsd, settings.VndPerUsd)
                .SetProperty(value => value.ProMonthlyPrice, settings.ProMonthlyPrice)
                .SetProperty(value => value.MaxMonthlyPrice, settings.MaxMonthlyPrice)
                .SetProperty(value => value.UltraMonthlyPrice, settings.UltraMonthlyPrice)
                .SetProperty(value => value.ProEnabled, settings.ProEnabled)
                .SetProperty(value => value.MaxEnabled, settings.MaxEnabled)
                .SetProperty(value => value.UltraEnabled, settings.UltraEnabled)
                .SetProperty(value => value.SixMonthsDiscountPercent, settings.SixMonthsDiscountPercent)
                .SetProperty(value => value.OneYearDiscountPercent, settings.OneYearDiscountPercent)
                .SetProperty(value => value.SessionWindowHours, settings.SessionWindowHours)
                .SetProperty(value => value.ProSessionBudgetUsd, settings.ProSessionBudgetUsd)
                .SetProperty(value => value.ProWeeklyBudgetUsd, settings.ProWeeklyBudgetUsd)
                .SetProperty(value => value.FreeSessionMultiplier, settings.FreeSessionMultiplier)
                .SetProperty(value => value.FreeWeeklyMultiplier, settings.FreeWeeklyMultiplier)
                .SetProperty(value => value.MaxSessionMultiplier, settings.MaxSessionMultiplier)
                .SetProperty(value => value.MaxWeeklyMultiplier, settings.MaxWeeklyMultiplier)
                .SetProperty(value => value.UltraSessionMultiplier, settings.UltraSessionMultiplier)
                .SetProperty(value => value.UltraWeeklyMultiplier, settings.UltraWeeklyMultiplier)
                .SetProperty(value => value.StripeTaxEnabled, settings.StripeTaxEnabled)
                .SetProperty(value => value.TransferVatEnabled, settings.TransferVatEnabled)
                .SetProperty(value => value.TransferVatPercent, settings.TransferVatPercent)
                .SetProperty(value => value.Version, expectedVersion + 1)
                .SetProperty(value => value.UpdatedAt, settings.UpdatedAt)
                .SetProperty(value => value.UpdatedByUserId, settings.UpdatedByUserId), cancellationToken) == 1;

    public async Task<IReadOnlyList<BillingPromotionEntity>> ListLiveCampaignsAsync(Guid? ownerTenantId, DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await Promotions.AsNoTracking()
            .Where(value => value.TenantId == ownerTenantId && value.Kind == BillingPromotionKind.Campaign && value.IsActive &&
                value.StartsAt <= now && (value.EndsAt == null || value.EndsAt > now))
            .ToListAsync(cancellationToken);

    public Task<BillingPromotionEntity?> GetCouponByCodeAsync(string normalizedCode,
        CancellationToken cancellationToken) =>
        Promotions.AsNoTracking().SingleOrDefaultAsync(
            value => value.Kind == BillingPromotionKind.Coupon && value.Code == normalizedCode, cancellationToken);

    public async Task<IReadOnlyList<BillingPromotionEntity>> ListPromotionsAsync(Guid? ownerTenantId,
        BillingPromotionKind? kind, CancellationToken cancellationToken) =>
        await Promotions.AsNoTracking()
            .Where(value => value.TenantId == ownerTenantId && (kind == null || value.Kind == kind))
            .OrderByDescending(value => value.CreatedAt)
            .ToListAsync(cancellationToken);

    public Task<BillingPromotionEntity?> GetPromotionAsync(Guid id, CancellationToken cancellationToken) =>
        Promotions.AsNoTracking().SingleOrDefaultAsync(value => value.Id == id, cancellationToken);

    public Task<bool> CodeExistsAsync(string normalizedCode, CancellationToken cancellationToken) =>
        Promotions.AnyAsync(value => value.Code == normalizedCode, cancellationToken);

    public async Task AddPromotionAsync(BillingPromotionEntity promotion, CancellationToken cancellationToken)
    {
        await context.Set<BillingPromotionEntity>().AddAsync(promotion, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> TryUpdatePromotionAsync(BillingPromotionEntity promotion, int expectedVersion,
        CancellationToken cancellationToken) =>
        await context.Set<BillingPromotionEntity>()
            .Where(value => value.Id == promotion.Id && value.Version == expectedVersion)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Name, promotion.Name)
                .SetProperty(value => value.Plans, promotion.Plans)
                .SetProperty(value => value.StartsAt, promotion.StartsAt)
                .SetProperty(value => value.EndsAt, promotion.EndsAt)
                .SetProperty(value => value.MaxRedemptions, promotion.MaxRedemptions)
                .SetProperty(value => value.IsActive, promotion.IsActive)
                .SetProperty(value => value.Version, expectedVersion + 1)
                .SetProperty(value => value.UpdatedAt, promotion.UpdatedAt)
                .SetProperty(value => value.UpdatedByUserId, promotion.UpdatedByUserId), cancellationToken) == 1;

    public async Task<bool> TryDeletePromotionAsync(Guid id, int expectedVersion,
        CancellationToken cancellationToken) =>
        await context.Set<BillingPromotionEntity>()
            .Where(value => value.Id == id && value.Version == expectedVersion &&
                !context.Set<BillingPromotionRedemptionEntity>().Any(redemption => redemption.PromotionId == id))
            .ExecuteDeleteAsync(cancellationToken) == 1;

    public async Task<IReadOnlyDictionary<Guid, int>> CountUsesAsync(IReadOnlyCollection<Guid> promotionIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (promotionIds.Count == 0) return new Dictionary<Guid, int>();
        return await Redemptions.AsNoTracking()
            .Where(value => promotionIds.Contains(value.PromotionId) &&
                (value.Status == BillingRedemptionStatus.Redeemed ||
                 (value.Status == BillingRedemptionStatus.Pending && value.ExpiresAt > now)))
            .GroupBy(value => value.PromotionId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(value => value.Key, value => value.Count, cancellationToken);
    }

    // Transaction-scoped: serializes cap checks of one promotion across concurrent checkouts.
    public async Task LockPromotionAsync(Guid promotionId, CancellationToken cancellationToken) =>
        await context.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({promotionId.ToString()}, 73422))", cancellationToken);

    public Task<bool> HasRedeemedAsync(Guid promotionId, Guid userId, CancellationToken cancellationToken) =>
        Redemptions.AnyAsync(value => value.PromotionId == promotionId && value.UserId == userId &&
            value.Status == BillingRedemptionStatus.Redeemed, cancellationToken);

    public Task<bool> HasAnyRedemptionAsync(Guid promotionId, CancellationToken cancellationToken) =>
        Redemptions.AnyAsync(value => value.PromotionId == promotionId, cancellationToken);

    public async Task AddRedemptionAsync(BillingPromotionRedemptionEntity redemption,
        CancellationToken cancellationToken) =>
        await context.Set<BillingPromotionRedemptionEntity>().AddAsync(redemption, cancellationToken);

    public Task ReleasePendingAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Set<BillingPromotionRedemptionEntity>()
            .Where(value => value.UserId == userId && value.Status == BillingRedemptionStatus.Pending)
            .ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Status, BillingRedemptionStatus.Released),
                cancellationToken);

    public Task<BillingPromotionRedemptionEntity?> GetRedemptionAsync(Guid id, CancellationToken cancellationToken) =>
        Redemptions.AsNoTracking().SingleOrDefaultAsync(value => value.Id == id, cancellationToken);

    public Task MarkRedeemedAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken) =>
        context.Set<BillingPromotionRedemptionEntity>()
            .Where(value => value.Id == id && value.Status != BillingRedemptionStatus.Redeemed)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(value => value.Status, BillingRedemptionStatus.Redeemed)
                .SetProperty(value => value.RedeemedAt, now), cancellationToken);
}
