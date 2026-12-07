using Lumora.Core.Application.Constants;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Models;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

public sealed class BillingPriceResolver(IBillingCatalogRepository repository, TimeProvider timeProvider)
    : IBillingPriceResolver
{
    public async Task<BillingCatalogSettings> GetSettingsAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        if (tenantId is Guid tenant && await repository.GetTenantSettingsAsync(tenant, cancellationToken) is { } own)
            return own;
        return await repository.GetPlatformSettingsAsync(cancellationToken) is { Version: > 0 } settings
            ? settings
            : throw new InvalidOperationException("The billing settings are missing.");
    }

    public bool IsTrialEligible(BillingCatalogSettings settings, SubscriptionEntity? subscription) =>
        settings.TrialEnabled && subscription?.HasEverHadAccess != true;

    public async Task<BillingPriceQuote?> QuoteAsync(BillingCatalogSettings settings, SubscriptionPlan plan,
        string? couponCode, Guid? userId, bool trialEligible, CancellationToken cancellationToken,
        SubscriptionTier tier = SubscriptionTier.Pro)
    {
        if (!SubscriptionPlans.IsSupported(plan) || !BillingPricingRules.IsPaid(tier) ||
            !settings.IsEnabled(tier, plan)) return null;

        var now = timeProvider.GetUtcNow();
        var regular = settings.PriceOf(tier, plan);
        // Promotions belong to the owner of the price list: the platform's apply where its prices do, a tenant's
        // only in that tenant.
        var campaigns = (await repository.ListLiveCampaignsAsync(settings.OwnerTenantId, now, cancellationToken))
            .Where(campaign => campaign.Plans.Applies(plan)).ToList();
        var code = string.IsNullOrWhiteSpace(couponCode) ? null : BillingPricingRules.NormalizeCode(couponCode);
        var coupon = code is not null && BillingPricingRules.IsValidCode(code)
            ? await repository.GetCouponByCodeAsync(code, cancellationToken) is { } found &&
              found.TenantId == settings.OwnerTenantId ? found : null
            : null;

        var ids = campaigns.Select(campaign => campaign.Id).ToList();
        if (coupon is not null) ids.Add(coupon.Id);
        var uses = await repository.CountUsesAsync(ids, now, cancellationToken);

        BillingPromotionEntity? campaign = null;
        foreach (var candidate in campaigns.OrderByDescending(value => value.DiscountPercent))
        {
            if (await IsUsableAsync(candidate, uses, userId, cancellationToken) is null)
            {
                campaign = candidate;
                break;
            }
        }

        var status = BillingCouponStatus.None;
        var chosen = campaign;
        if (code is not null)
        {
            status = coupon is null || !coupon.IsActive ? BillingCouponStatus.NotFound
                : now < coupon.StartsAt || (coupon.EndsAt is { } end && now >= end) ? BillingCouponStatus.NotActive
                : !coupon.Plans.Applies(plan) ? BillingCouponStatus.NotApplicable
                : await IsUsableAsync(coupon, uses, userId, cancellationToken) ?? BillingCouponStatus.Applied;
            if (status == BillingCouponStatus.Applied)
            {
                if (campaign is not null && campaign.DiscountPercent >= coupon!.DiscountPercent)
                    status = BillingCouponStatus.CampaignBetter;
                else
                    chosen = coupon;
            }
        }

        var first = chosen is null ? regular : BillingPricingRules.ApplyDiscount(regular, chosen.DiscountPercent);
        return new(plan, SubscriptionPlans.GetDurationInMonths(plan), regular, first, SubscriptionPlans.Currency,
            chosen, status, trialEligible && settings.TrialEnabled ? settings.TrialDays : null, tier);
    }

    /// <summary>Null when the promotion can still be used by this caller, otherwise the reason it cannot.</summary>
    private async Task<BillingCouponStatus?> IsUsableAsync(BillingPromotionEntity promotion,
        IReadOnlyDictionary<Guid, int> uses, Guid? userId, CancellationToken cancellationToken)
    {
        if (promotion.MaxRedemptions is int max && uses.GetValueOrDefault(promotion.Id) >= max)
            return BillingCouponStatus.LimitReached;
        if (userId is Guid user && await repository.HasRedeemedAsync(promotion.Id, user, cancellationToken))
            return BillingCouponStatus.AlreadyUsed;
        return null;
    }
}
