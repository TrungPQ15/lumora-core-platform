using System.Text.RegularExpressions;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Features.Billing;

/// <summary>Limits shared by validation, database constraints and price calculation.</summary>
public static partial class BillingPricingRules
{
    public const decimal MinimumPrice = 5m;
    public const decimal MaximumPrice = 10_000m;
    public const int MinimumDiscountPercent = 1;
    /// <summary>With the $5 floor the smallest charge stays above Stripe's $0.50 minimum.</summary>
    public const int MaximumDiscountPercent = 90;
    public const int MinimumTrialDays = 1;
    public const int MaximumTrialDays = 90;
    public const int DefaultTrialDays = 7;
    public const int MaximumNameLength = 120;
    public const int MinimumCodeLength = 3;
    public const int MaximumCodeLength = 32;
    public const int MaximumRedemptions = 1_000_000;
    public const decimal DefaultVndPerUsd = 26_000m;
    public const decimal MinimumVndPerUsd = 1_000m;
    public const decimal MaximumVndPerUsd = 100_000m;
    /// <summary>Transfer amounts are whole thousands of VND, rounded up so the payer never pays less.</summary>
    public const decimal VndRoundingStep = 1_000m;

    public const decimal DefaultProMonthlyPrice = 45m;
    public const decimal DefaultMaxMonthlyPrice = 100m;
    public const decimal DefaultUltraMonthlyPrice = 200m;
    public const int DefaultSixMonthsDiscountPercent = 7;
    public const int DefaultOneYearDiscountPercent = 15;
    public const int MaximumPeriodDiscountPercent = 50;
    public const int DefaultSessionWindowHours = 5;
    public const int MinimumSessionWindowHours = 1;
    public const int MaximumSessionWindowHours = 24;
    /// <summary>
    /// Pro's model-cost allowance. With the weekly default a Pro account costs at most about $12 a month, so Max (5×)
    /// and Ultra (10×) stay below their yearly price per month.
    /// </summary>
    public const decimal DefaultProSessionBudgetUsd = 0.75m;
    public const decimal DefaultProWeeklyBudgetUsd = 2.75m;
    public const decimal MinimumBudgetUsd = 0.01m;
    public const decimal MaximumBudgetUsd = 10_000m;
    /// <summary>Free gets a tenth of Pro, Max five times and Ultra ten times, per session and per week.</summary>
    public const decimal DefaultFreeMultiplier = 0.1m;
    public const decimal DefaultMaxMultiplier = 5m;
    public const decimal DefaultUltraMultiplier = 10m;
    public const decimal MinimumMultiplier = 0.01m;
    public const decimal MaximumMultiplier = 100m;
    public const decimal DefaultTransferVatPercent = 10m;
    public const decimal MaximumTransferVatPercent = 30m;
    /// <summary>The smallest upgrade charge, so a last-day upgrade is still a real payment.</summary>
    public const decimal MinimumUpgradeCharge = 1m;
    /// <summary>Weeks per month used for the worst-case monthly model cost.</summary>
    public const decimal WeeksPerMonth = 52m / 12m;

    /// <summary>Months covered by one payment of <paramref name="plan"/>.</summary>
    public static int MonthsOf(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.OneMonth => 1,
        SubscriptionPlan.SixMonths => 6,
        SubscriptionPlan.OneYear => 12,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unsupported subscription plan.")
    };

    /// <summary>Monthly price × months, less the period discount, rounded to whole cents.</summary>
    public static decimal PeriodPrice(decimal monthlyPrice, SubscriptionPlan plan, int discountPercent) =>
        decimal.Round(monthlyPrice * MonthsOf(plan) * (100 - discountPercent) / 100m, 2,
            MidpointRounding.AwayFromZero);

    /// <summary>
    /// The charge for moving to a dearer tier for the rest of a period: the difference in monthly price for the days
    /// left, at least <see cref="MinimumUpgradeCharge"/>.
    /// </summary>
    public static decimal UpgradeCharge(decimal currentMonthly, decimal targetMonthly, DateTime now, DateTime paidThrough)
    {
        var days = Math.Max(0m, (decimal)(paidThrough - now).TotalDays);
        var amount = decimal.Round((targetMonthly - currentMonthly) * days / (365m / 12m), 2,
            MidpointRounding.AwayFromZero);
        return Math.Max(MinimumUpgradeCharge, amount);
    }

    /// <summary>Adds VAT at <paramref name="percent"/>, rounded to whole cents.</summary>
    public static decimal WithVat(decimal amount, decimal percent) =>
        decimal.Round(amount * (100m + percent) / 100m, 2, MidpointRounding.AwayFromZero);

    /// <summary>Paid tiers ranked: Pro &lt; Max &lt; Ultra.</summary>
    public static bool IsPaid(SubscriptionTier tier) => tier is SubscriptionTier.Pro or SubscriptionTier.Max
        or SubscriptionTier.Ultra;

    public static bool IsValidVndPerUsd(decimal rate) =>
        rate is >= MinimumVndPerUsd and <= MaximumVndPerUsd && decimal.Round(rate, 2) == rate;

    /// <summary>The VND amount of a USD price at <paramref name="vndPerUsd"/>, rounded up to the next 1,000 VND.</summary>
    public static decimal ToVnd(decimal usd, decimal vndPerUsd) =>
        decimal.Ceiling(usd * vndPerUsd / VndRoundingStep) * VndRoundingStep;

    public static bool IsValidPrice(decimal price) =>
        price is >= MinimumPrice and <= MaximumPrice && decimal.Round(price, 2) == price;

    public static bool IsValidCode(string? code) => code is not null && CodePattern().IsMatch(code);

    /// <summary>Codes are compared case-insensitively and stored upper-case.</summary>
    public static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

    /// <summary>The first-period amount after a percentage discount, rounded to whole cents.</summary>
    public static decimal ApplyDiscount(decimal regular, int percent) =>
        decimal.Round(regular * (100 - percent) / 100m, 2, MidpointRounding.AwayFromZero);

    public static bool Applies(this BillingPromotionPlans plans, SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.OneMonth => plans.HasFlag(BillingPromotionPlans.OneMonth),
        SubscriptionPlan.SixMonths => plans.HasFlag(BillingPromotionPlans.SixMonths),
        SubscriptionPlan.OneYear => plans.HasFlag(BillingPromotionPlans.OneYear),
        _ => false
    };

    [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]{2,31}$")]
    private static partial Regex CodePattern();
}
