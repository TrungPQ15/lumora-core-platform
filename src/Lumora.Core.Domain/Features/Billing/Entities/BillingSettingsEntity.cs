using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;

namespace Lumora.Core.Domain.Entities;

/// <summary>
/// Prices, the trial offer, tax and chat usage limits (every tier, Free included, gets a multiple of Pro's allowance).
/// A paid tier's price for a period is its monthly price × months, less that period's discount. The platform keeps one
/// set (<see cref="BillingSettingsEntity"/>); a tenant may keep its own (<see cref="TenantBillingSettingsEntity"/>),
/// which then replaces the platform set for that tenant.
/// </summary>
public abstract class BillingCatalogSettings
{
    /// <summary>Legacy period prices (Premium before tiers). Kept equal to Pro's price for older readers.</summary>
    public decimal OneMonthPrice { get; set; }
    public decimal SixMonthsPrice { get; set; }
    public decimal OneYearPrice { get; set; }
    public bool OneMonthEnabled { get; set; } = true;
    public bool SixMonthsEnabled { get; set; } = true;
    public bool OneYearEnabled { get; set; } = true;
    public bool TrialEnabled { get; set; }
    public int TrialDays { get; set; }
    /// <summary>Offers bank transfer (VietQR) next to card checkout, when the transfer account is configured.</summary>
    public bool BankTransferEnabled { get; set; }
    /// <summary>
    /// Offers card checkout (Stripe), when Stripe is configured (2026-12-06). Off stops new card checkouts only:
    /// subscriptions already on a card keep renewing and can still be managed.
    /// </summary>
    public bool CardPaymentsEnabled { get; set; } = true;
    /// <summary>VND charged per USD of the quoted price for a bank transfer.</summary>
    public decimal VndPerUsd { get; set; } = BillingPricingRules.DefaultVndPerUsd;

    public decimal ProMonthlyPrice { get; set; } = BillingPricingRules.DefaultProMonthlyPrice;
    public decimal MaxMonthlyPrice { get; set; } = BillingPricingRules.DefaultMaxMonthlyPrice;
    public decimal UltraMonthlyPrice { get; set; } = BillingPricingRules.DefaultUltraMonthlyPrice;
    public bool ProEnabled { get; set; } = true;
    public bool MaxEnabled { get; set; } = true;
    public bool UltraEnabled { get; set; } = true;
    /// <summary>Percent saved by paying for 6 months at once.</summary>
    public int SixMonthsDiscountPercent { get; set; } = BillingPricingRules.DefaultSixMonthsDiscountPercent;
    /// <summary>Percent saved by paying for 12 months at once.</summary>
    public int OneYearDiscountPercent { get; set; } = BillingPricingRules.DefaultOneYearDiscountPercent;

    /// <summary>Length of a usage session; it opens with the first message after the previous one ended.</summary>
    public int SessionWindowHours { get; set; } = BillingPricingRules.DefaultSessionWindowHours;
    /// <summary>
    /// Pro's model-cost allowance (USD) per session and per week. Every other tier gets a multiple of it, Free
    /// included, so all tiers are limited the same way.
    /// </summary>
    public decimal ProSessionBudgetUsd { get; set; } = BillingPricingRules.DefaultProSessionBudgetUsd;
    public decimal ProWeeklyBudgetUsd { get; set; } = BillingPricingRules.DefaultProWeeklyBudgetUsd;
    public decimal FreeSessionMultiplier { get; set; } = BillingPricingRules.DefaultFreeMultiplier;
    public decimal FreeWeeklyMultiplier { get; set; } = BillingPricingRules.DefaultFreeMultiplier;
    public decimal MaxSessionMultiplier { get; set; } = BillingPricingRules.DefaultMaxMultiplier;
    public decimal MaxWeeklyMultiplier { get; set; } = BillingPricingRules.DefaultMaxMultiplier;
    public decimal UltraSessionMultiplier { get; set; } = BillingPricingRules.DefaultUltraMultiplier;
    public decimal UltraWeeklyMultiplier { get; set; } = BillingPricingRules.DefaultUltraMultiplier;

    /// <summary>Lets Stripe Tax add tax at card checkout (needs Stripe Tax set up in the Stripe account).</summary>
    public bool StripeTaxEnabled { get; set; }
    /// <summary>Adds <see cref="TransferVatPercent"/> to bank-transfer amounts.</summary>
    public bool TransferVatEnabled { get; set; }
    public decimal TransferVatPercent { get; set; } = BillingPricingRules.DefaultTransferVatPercent;

    public int Version { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }

    /// <summary>The tenant whose own settings these are; null for the platform settings.</summary>
    public abstract Guid? OwnerTenantId { get; }

    /// <summary>Pro's price for a period (the legacy single-tier price).</summary>
    public decimal PriceOf(SubscriptionPlan plan) => PriceOf(SubscriptionTier.Pro, plan);

    public decimal PriceOf(SubscriptionTier tier, SubscriptionPlan plan) =>
        BillingPricingRules.PeriodPrice(MonthlyPriceOf(tier), plan, DiscountPercentOf(plan));

    public decimal MonthlyPriceOf(SubscriptionTier tier) => tier switch
    {
        SubscriptionTier.Pro => ProMonthlyPrice,
        SubscriptionTier.Max => MaxMonthlyPrice,
        SubscriptionTier.Ultra => UltraMonthlyPrice,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Only paid tiers have a price.")
    };

    public int DiscountPercentOf(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.OneMonth => 0,
        SubscriptionPlan.SixMonths => SixMonthsDiscountPercent,
        SubscriptionPlan.OneYear => OneYearDiscountPercent,
        _ => throw new ArgumentOutOfRangeException(nameof(plan), plan, "Unsupported subscription plan.")
    };

    public bool IsEnabled(SubscriptionPlan plan) => plan switch
    {
        SubscriptionPlan.OneMonth => OneMonthEnabled,
        SubscriptionPlan.SixMonths => SixMonthsEnabled,
        SubscriptionPlan.OneYear => OneYearEnabled,
        _ => false
    };

    public bool IsEnabled(SubscriptionTier tier) => tier switch
    {
        SubscriptionTier.Pro => ProEnabled,
        SubscriptionTier.Max => MaxEnabled,
        SubscriptionTier.Ultra => UltraEnabled,
        _ => false
    };

    public bool IsEnabled(SubscriptionTier tier, SubscriptionPlan plan) => IsEnabled(tier) && IsEnabled(plan);

    /// <summary>How many times Pro's allowance <paramref name="tier"/> gets per session; Pro is the base (1).</summary>
    public decimal SessionMultiplierOf(SubscriptionTier tier) => tier switch
    {
        SubscriptionTier.Free => FreeSessionMultiplier,
        SubscriptionTier.Pro => 1m,
        SubscriptionTier.Max => MaxSessionMultiplier,
        SubscriptionTier.Ultra => UltraSessionMultiplier,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unsupported subscription tier.")
    };

    /// <summary>How many times Pro's allowance <paramref name="tier"/> gets per week; Pro is the base (1).</summary>
    public decimal WeeklyMultiplierOf(SubscriptionTier tier) => tier switch
    {
        SubscriptionTier.Free => FreeWeeklyMultiplier,
        SubscriptionTier.Pro => 1m,
        SubscriptionTier.Max => MaxWeeklyMultiplier,
        SubscriptionTier.Ultra => UltraWeeklyMultiplier,
        _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unsupported subscription tier.")
    };

    /// <summary>Sets a tier's multiples of Pro's allowance. Pro is the base and cannot be changed.</summary>
    public void SetMultipliers(SubscriptionTier tier, decimal session, decimal weekly)
    {
        switch (tier)
        {
            case SubscriptionTier.Free: (FreeSessionMultiplier, FreeWeeklyMultiplier) = (session, weekly); break;
            case SubscriptionTier.Max: (MaxSessionMultiplier, MaxWeeklyMultiplier) = (session, weekly); break;
            case SubscriptionTier.Ultra: (UltraSessionMultiplier, UltraWeeklyMultiplier) = (session, weekly); break;
            default: throw new ArgumentOutOfRangeException(nameof(tier), tier, "Pro is the base of the multipliers.");
        }
    }

    /// <summary>The model-cost allowance (USD) of a tier per session.</summary>
    public decimal SessionBudgetOf(SubscriptionTier tier) => ProSessionBudgetUsd * SessionMultiplierOf(tier);

    /// <summary>The model-cost allowance (USD) of a tier per week.</summary>
    public decimal WeeklyBudgetOf(SubscriptionTier tier) => ProWeeklyBudgetUsd * WeeklyMultiplierOf(tier);

    /// <summary>Keeps the legacy period prices equal to Pro's, which also satisfies their database checks.</summary>
    public void SyncLegacyPrices()
    {
        OneMonthPrice = PriceOf(SubscriptionTier.Pro, SubscriptionPlan.OneMonth);
        SixMonthsPrice = PriceOf(SubscriptionTier.Pro, SubscriptionPlan.SixMonths);
        OneYearPrice = PriceOf(SubscriptionTier.Pro, SubscriptionPlan.OneYear);
    }

    /// <summary>Copies every setting (not the version or owner) from <paramref name="source"/>.</summary>
    public void CopyValuesFrom(BillingCatalogSettings source)
    {
        OneMonthPrice = source.OneMonthPrice;
        SixMonthsPrice = source.SixMonthsPrice;
        OneYearPrice = source.OneYearPrice;
        OneMonthEnabled = source.OneMonthEnabled;
        SixMonthsEnabled = source.SixMonthsEnabled;
        OneYearEnabled = source.OneYearEnabled;
        TrialEnabled = source.TrialEnabled;
        TrialDays = source.TrialDays;
        BankTransferEnabled = source.BankTransferEnabled;
        CardPaymentsEnabled = source.CardPaymentsEnabled;
        VndPerUsd = source.VndPerUsd;
        ProMonthlyPrice = source.ProMonthlyPrice;
        MaxMonthlyPrice = source.MaxMonthlyPrice;
        UltraMonthlyPrice = source.UltraMonthlyPrice;
        ProEnabled = source.ProEnabled;
        MaxEnabled = source.MaxEnabled;
        UltraEnabled = source.UltraEnabled;
        SixMonthsDiscountPercent = source.SixMonthsDiscountPercent;
        OneYearDiscountPercent = source.OneYearDiscountPercent;
        SessionWindowHours = source.SessionWindowHours;
        ProSessionBudgetUsd = source.ProSessionBudgetUsd;
        ProWeeklyBudgetUsd = source.ProWeeklyBudgetUsd;
        FreeSessionMultiplier = source.FreeSessionMultiplier;
        FreeWeeklyMultiplier = source.FreeWeeklyMultiplier;
        MaxSessionMultiplier = source.MaxSessionMultiplier;
        MaxWeeklyMultiplier = source.MaxWeeklyMultiplier;
        UltraSessionMultiplier = source.UltraSessionMultiplier;
        UltraWeeklyMultiplier = source.UltraWeeklyMultiplier;
        StripeTaxEnabled = source.StripeTaxEnabled;
        TransferVatEnabled = source.TransferVatEnabled;
        TransferVatPercent = source.TransferVatPercent;
    }
}

/// <summary>The platform's billing settings: one row, used by every tenant without settings of its own.</summary>
public sealed class BillingSettingsEntity : BillingCatalogSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;

    public override Guid? OwnerTenantId => null;
}

/// <summary>A tenant's own billing settings; while a tenant has none it uses the platform's.</summary>
public sealed class TenantBillingSettingsEntity : BillingCatalogSettings
{
    public Guid TenantId { get; set; }

    public override Guid? OwnerTenantId => TenantId;
}
