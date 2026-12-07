using Lumora.Core.Application.Common;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Models;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

public sealed class BillingPricingService(IBillingPriceResolver resolver, ISubscriptionRepository subscriptions)
    : IBillingPricingService
{
    public async Task<IReadOnlyList<SubscriptionPlanResponse>> GetPlansAsync(Guid userId, Guid? tenantId,
        CancellationToken cancellationToken)
    {
        var settings = await resolver.GetSettingsAsync(tenantId, cancellationToken);
        var trial = resolver.IsTrialEligible(settings,
            await SubscriptionOfAsync(userId, tenantId, cancellationToken));
        return await PlansOfAsync(settings, SubscriptionTier.Pro, userId, trial, cancellationToken);
    }

    public async Task<SubscriptionOffersResponse> GetOffersAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken)
    {
        var settings = await resolver.GetSettingsAsync(tenantId, cancellationToken);
        var trial = resolver.IsTrialEligible(settings,
            await SubscriptionOfAsync(userId, tenantId, cancellationToken));
        var tiers = new List<SubscriptionTierOffer>();
        foreach (var tier in PaidTiers)
        {
            var plans = await PlansOfAsync(settings, tier, userId, trial, cancellationToken);
            if (plans.Count == 0) continue;
            tiers.Add(new(tier, settings.MonthlyPriceOf(tier), plans));
        }
        return new(SubscriptionPlans.Currency, true, settings.SessionWindowHours, tiers, Allowances(settings),
            settings.TrialEnabled && trial ? settings.TrialDays : null);
    }

    private async Task<Domain.Entities.SubscriptionEntity?> SubscriptionOfAsync(Guid userId, Guid? tenantId,
        CancellationToken cancellationToken) =>
        tenantId is Guid tenant ? await subscriptions.GetAsync(userId, tenant, cancellationToken) : null;

    public static readonly SubscriptionTier[] PaidTiers = [SubscriptionTier.Pro, SubscriptionTier.Max, SubscriptionTier.Ultra];

    /// <summary>Every tier, Free included, ordered from the smallest.</summary>
    public static readonly SubscriptionTier[] AllTiers =
        [SubscriptionTier.Free, SubscriptionTier.Pro, SubscriptionTier.Max, SubscriptionTier.Ultra];

    /// <summary>Each tier's usage as a multiple of Pro's, per session and per week.</summary>
    public static IReadOnlyList<BillingTierAllowance> Allowances(Domain.Entities.BillingCatalogSettings settings) =>
        AllTiers.Select(tier => new BillingTierAllowance(
            tier, settings.SessionMultiplierOf(tier), settings.WeeklyMultiplierOf(tier))).ToList();

    private async Task<IReadOnlyList<SubscriptionPlanResponse>> PlansOfAsync(
        Domain.Entities.BillingCatalogSettings settings, SubscriptionTier tier, Guid userId, bool trial,
        CancellationToken cancellationToken)
    {
        var plans = new List<SubscriptionPlanResponse>();
        foreach (var plan in Enum.GetValues<SubscriptionPlan>())
        {
            if (await resolver.QuoteAsync(settings, plan, null, userId, trial, cancellationToken, tier)
                is not { } quote)
                continue;
            var discounted = quote.IsDiscounted;
            plans.Add(new(plan, quote.DurationMonths, quote.RegularAmount, quote.Currency,
                discounted ? quote.FirstPeriodAmount : null, discounted ? quote.Promotion!.DiscountPercent : null,
                discounted ? quote.Promotion!.Name : null, discounted ? quote.Promotion!.EndsAt : null,
                quote.TrialDays, tier, settings.DiscountPercentOf(plan)));
        }
        return plans;
    }

    public async Task<PublicPricingResponse> GetPublicAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        var settings = await resolver.GetSettingsAsync(tenantId, cancellationToken);
        var tiers = new List<PublicTierOffer>();
        foreach (var tier in AllTiers)
        {
            var paid = Domain.Features.Billing.BillingPricingRules.IsPaid(tier);
            var offers = paid
                ? await PublicPlansOfAsync(settings, tier, cancellationToken)
                : [];
            if (paid && offers.Count == 0) continue;
            tiers.Add(new(tier, paid ? settings.MonthlyPriceOf(tier) : 0m, settings.SessionMultiplierOf(tier),
                settings.WeeklyMultiplierOf(tier), offers));
        }
        var pro = tiers.FirstOrDefault(offer => offer.Tier == SubscriptionTier.Pro)?.Plans ?? [];
        return new(SubscriptionPlans.Currency, pro, settings.TrialEnabled ? settings.TrialDays : null, tiers,
            settings.SessionWindowHours);
    }

    private async Task<IReadOnlyList<SubscriptionPlanOffer>> PublicPlansOfAsync(
        Domain.Entities.BillingCatalogSettings settings, SubscriptionTier tier, CancellationToken cancellationToken)
    {
        var plans = new List<SubscriptionPlanOffer>();
        foreach (var plan in Enum.GetValues<SubscriptionPlan>())
        {
            if (await resolver.QuoteAsync(settings, plan, null, null, false, cancellationToken, tier) is not { } quote)
                continue;
            var discounted = quote.IsDiscounted;
            plans.Add(new(plan, quote.DurationMonths, quote.RegularAmount,
                discounted ? quote.FirstPeriodAmount : null, discounted ? quote.Promotion!.DiscountPercent : null,
                discounted ? quote.Promotion!.Name : null, discounted ? quote.Promotion!.EndsAt : null));
        }
        return plans;
    }

    public async Task<Result<BillingQuoteResponse>> QuoteAsync(Guid userId, Guid? tenantId, BillingQuoteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Plan is not { } plan || !SubscriptionPlans.IsSupported(plan))
            return Result<BillingQuoteResponse>.Failure(SubscriptionErrors.InvalidPlan);
        var tier = request.Tier ?? SubscriptionTier.Pro;
        if (!Domain.Features.Billing.BillingPricingRules.IsPaid(tier))
            return Result<BillingQuoteResponse>.Failure(SubscriptionTierErrors.InvalidTier);
        var settings = await resolver.GetSettingsAsync(tenantId, cancellationToken);
        var trial = resolver.IsTrialEligible(settings,
            await SubscriptionOfAsync(userId, tenantId, cancellationToken));
        var quote = await resolver.QuoteAsync(settings, plan, request.CouponCode, userId, trial, cancellationToken,
            tier);
        return quote is null
            ? Result<BillingQuoteResponse>.Failure(BillingCatalogErrors.PlanUnavailable)
            : Result<BillingQuoteResponse>.Success(ToResponse(quote));
    }

    public static BillingQuoteResponse ToResponse(BillingPriceQuote quote)
    {
        var promotion = quote.IsDiscounted ? quote.Promotion : null;
        return new(quote.Plan, quote.DurationMonths, quote.RegularAmount, quote.FirstPeriodAmount, quote.Currency,
            promotion?.DiscountPercent, promotion?.Kind, promotion?.Name, promotion?.EndsAt, quote.CouponStatus,
            quote.TrialDays, quote.Tier);
    }
}
