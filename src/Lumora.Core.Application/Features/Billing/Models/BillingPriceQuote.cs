using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Models;

/// <summary>A resolved price: the promotion it uses (if any) and the trial the caller may start.</summary>
public sealed record BillingPriceQuote(
    SubscriptionPlan Plan, int DurationMonths, decimal RegularAmount, decimal FirstPeriodAmount, string Currency,
    BillingPromotionEntity? Promotion, BillingCouponStatus CouponStatus, int? TrialDays,
    SubscriptionTier Tier = SubscriptionTier.Pro)
{
    public bool IsDiscounted => Promotion is not null && FirstPeriodAmount < RegularAmount;
}
