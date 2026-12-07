using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class BillingPricingTests
{
    private readonly FakeBillingCatalog _catalog = new();
    private readonly Guid _userId = Guid.NewGuid();

    private BillingPriceResolver Resolver => new(_catalog, TimeProvider.System);

    private Task<Lumora.Core.Application.Features.Billing.Models.BillingPriceQuote?> QuoteAsync(SubscriptionPlan plan,
        string? coupon = null, bool trial = false) =>
        Resolver.QuoteAsync(_catalog.Settings, plan, coupon, _userId, trial, default);

    [Fact]
    public async Task Regular_price_comes_from_settings_and_disabled_plans_are_not_offered()
    {
        // 6 × $50 less a 10% period discount.
        _catalog.Settings.SixMonthsDiscountPercent = 10;
        _catalog.Settings.OneYearEnabled = false;

        var six = await QuoteAsync(SubscriptionPlan.SixMonths);

        Assert.Equal(270m, six!.RegularAmount);
        Assert.Equal(270m, six.FirstPeriodAmount);
        Assert.False(six.IsDiscounted);
        Assert.Null(await QuoteAsync(SubscriptionPlan.OneYear));
    }

    [Fact]
    public async Task Largest_live_campaign_for_the_plan_applies_to_the_first_period()
    {
        _catalog.AddCampaign(10);
        var best = _catalog.AddCampaign(25, BillingPromotionPlans.SixMonths);
        _catalog.AddCampaign(50, BillingPromotionPlans.OneYear);
        var ended = _catalog.AddCampaign(80);
        ended.EndsAt = DateTimeOffset.UtcNow.AddMinutes(-1);

        var quote = await QuoteAsync(SubscriptionPlan.SixMonths);

        Assert.Same(best, quote!.Promotion);
        Assert.Equal(300m, quote.RegularAmount);
        Assert.Equal(225m, quote.FirstPeriodAmount);
    }

    [Theory]
    [InlineData(30, BillingCouponStatus.Applied, 35)]
    [InlineData(10, BillingCouponStatus.CampaignBetter, 40)]
    public async Task Coupon_and_campaign_do_not_stack_and_the_larger_discount_wins(
        int couponPercent, BillingCouponStatus status, int firstAmount)
    {
        _catalog.AddCampaign(20);
        _catalog.AddCoupon("SAVE", couponPercent);

        var quote = await QuoteAsync(SubscriptionPlan.OneMonth, " save ");

        Assert.Equal(status, quote!.CouponStatus);
        Assert.Equal(firstAmount, quote.FirstPeriodAmount);
    }

    [Fact]
    public async Task Coupon_rejections_explain_why()
    {
        _catalog.AddCoupon("SIX", 10, BillingPromotionPlans.SixMonths);
        _catalog.AddCoupon("OFF", 10).IsActive = false;
        _catalog.AddCoupon("LATER", 10).StartsAt = DateTimeOffset.UtcNow.AddDays(1);
        var full = _catalog.AddCoupon("FULL", 10, max: 1);
        _catalog.Redemptions.Add(new()
        {
            PromotionId = full.Id,
            UserId = Guid.NewGuid(),
            Status = BillingRedemptionStatus.Pending,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1)
        });
        var used = _catalog.AddCoupon("USED", 10);
        _catalog.Redemptions.Add(new()
        {
            PromotionId = used.Id,
            UserId = _userId,
            Status = BillingRedemptionStatus.Redeemed
        });

        Assert.Equal(BillingCouponStatus.NotFound, (await QuoteAsync(SubscriptionPlan.OneMonth, "NOPE"))!.CouponStatus);
        Assert.Equal(BillingCouponStatus.NotFound, (await QuoteAsync(SubscriptionPlan.OneMonth, "OFF"))!.CouponStatus);
        Assert.Equal(BillingCouponStatus.NotFound, (await QuoteAsync(SubscriptionPlan.OneMonth, "x"))!.CouponStatus);
        Assert.Equal(BillingCouponStatus.NotActive, (await QuoteAsync(SubscriptionPlan.OneMonth, "LATER"))!.CouponStatus);
        Assert.Equal(BillingCouponStatus.NotApplicable, (await QuoteAsync(SubscriptionPlan.OneMonth, "SIX"))!.CouponStatus);
        Assert.Equal(BillingCouponStatus.LimitReached, (await QuoteAsync(SubscriptionPlan.OneMonth, "FULL"))!.CouponStatus);
        Assert.Equal(BillingCouponStatus.AlreadyUsed, (await QuoteAsync(SubscriptionPlan.OneMonth, "USED"))!.CouponStatus);
        Assert.Equal(50m, (await QuoteAsync(SubscriptionPlan.OneMonth, "SIX"))!.FirstPeriodAmount);
    }

    [Fact]
    public async Task Expired_reservations_free_their_use_again()
    {
        var coupon = _catalog.AddCoupon("ONE", 10, max: 1);
        _catalog.Redemptions.Add(new()
        {
            PromotionId = coupon.Id,
            UserId = Guid.NewGuid(),
            Status = BillingRedemptionStatus.Pending,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        });

        Assert.Equal(BillingCouponStatus.Applied, (await QuoteAsync(SubscriptionPlan.OneMonth, "ONE"))!.CouponStatus);
    }

    [Fact]
    public async Task Capped_or_already_redeemed_campaign_falls_back_to_the_next_one()
    {
        var full = _catalog.AddCampaign(40, max: 1);
        _catalog.Redemptions.Add(new()
        {
            PromotionId = full.Id,
            UserId = Guid.NewGuid(),
            Status = BillingRedemptionStatus.Redeemed
        });
        var next = _catalog.AddCampaign(15);

        Assert.Same(next, (await QuoteAsync(SubscriptionPlan.OneMonth))!.Promotion);
    }

    [Fact]
    public void Trial_is_offered_once_and_only_to_accounts_without_previous_access()
    {
        _catalog.Settings.TrialEnabled = true;
        var used = new SubscriptionEntity(_userId, Guid.NewGuid());
        used.MarkTrialUsed(DateTime.UtcNow);
        var paid = new SubscriptionEntity(_userId, Guid.NewGuid());
        paid.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, DateTime.UtcNow);

        Assert.True(Resolver.IsTrialEligible(_catalog.Settings, null));
        Assert.True(Resolver.IsTrialEligible(_catalog.Settings, new SubscriptionEntity(_userId, Guid.NewGuid())));
        Assert.False(Resolver.IsTrialEligible(_catalog.Settings, used));
        Assert.False(Resolver.IsTrialEligible(_catalog.Settings, paid));
        _catalog.Settings.TrialEnabled = false;
        Assert.False(Resolver.IsTrialEligible(_catalog.Settings, null));
    }

    [Theory]
    [InlineData(50, "active", 0, null, true)]
    [InlineData(40, "active", 0, 40, true)]
    [InlineData(39, "active", 0, 40, false)]
    [InlineData(0, "trialing", 7, null, true)]
    [InlineData(0, "trialing", 0, null, false)]
    [InlineData(0, "active", 7, null, false)]
    public void Entitlement_accepts_only_the_recorded_amounts(int paid, string status, int trialDays,
        int? first, bool expected) =>
        Assert.Equal(expected, RecurringBillingService.IsEntitled(new("sub", "cus", SubscriptionPlan.OneMonth,
            status, false, "in", DateTime.UtcNow.AddDays(7), paid, "usd", 50m, first, trialDays)));

    [Fact]
    public async Task Public_pricing_lists_every_tier_on_sale_without_internal_or_account_data()
    {
        _catalog.Settings.UltraEnabled = false;
        _catalog.AddCoupon("SECRET", 50);
        _catalog.AddCampaign(10, BillingPromotionPlans.OneMonth);
        var service = new BillingPricingService(Resolver, null!);

        var pricing = await service.GetPublicAsync(null, default);

        Assert.Equal([SubscriptionTier.Free, SubscriptionTier.Pro, SubscriptionTier.Max],
            pricing.Tiers.Select(offer => offer.Tier));
        var free = pricing.Tiers[0];
        Assert.Equal(0m, free.MonthlyPrice);
        Assert.Empty(free.Plans);
        var max = pricing.Tiers[2];
        Assert.Equal(_catalog.Settings.MaxMonthlyPrice, max.MonthlyPrice);
        Assert.Equal(_catalog.Settings.MaxSessionMultiplier, max.SessionMultiplier);
        var month = max.Plans.Single(offer => offer.Plan == SubscriptionPlan.OneMonth);
        Assert.Equal(10, month.DiscountPercent);
        Assert.Equal(pricing.Tiers[1].Plans, pricing.Plans);
        Assert.Equal(_catalog.Settings.SessionWindowHours, pricing.SessionWindowHours);
        var json = System.Text.Json.JsonSerializer.Serialize(pricing);
        Assert.DoesNotContain("SECRET", json);
        Assert.DoesNotContain("Budget", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UserId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("TenantId", json, StringComparison.OrdinalIgnoreCase);
    }
}
