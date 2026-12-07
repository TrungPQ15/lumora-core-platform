using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Contracts;

/// <summary>Why a coupon was or was not applied to a quote.</summary>
public enum BillingCouponStatus
{
    None,
    Applied,
    NotFound,
    NotActive,
    NotApplicable,
    LimitReached,
    AlreadyUsed,
    /// <summary>The coupon is valid but a live campaign already gives a larger discount.</summary>
    CampaignBetter
}

public sealed record BillingQuoteRequest
{
    public SubscriptionPlan? Plan { get; init; }
    /// <summary>Pro when omitted.</summary>
    public SubscriptionTier? Tier { get; init; }
    public string? CouponCode { get; init; }
}

/// <summary>What checkout will charge: the first period (after any discount) and every renewal after it.</summary>
public sealed record BillingQuoteResponse(
    SubscriptionPlan Plan, int DurationMonths, decimal RegularAmount, decimal FirstPeriodAmount, string Currency,
    int? DiscountPercent, BillingPromotionKind? PromotionKind, string? PromotionName, DateTimeOffset? PromotionEndsAt,
    BillingCouponStatus CouponStatus, int? TrialDays, SubscriptionTier Tier = SubscriptionTier.Pro);

/// <summary>
/// Anonymous pricing for the marketing site: prices with live campaigns; never coupons, model-cost budgets or anything
/// about one account or organization. <see cref="Plans"/> are Pro's periods (kept for older readers);
/// <see cref="Tiers"/> lists Free and every tier on sale.
/// </summary>
public sealed record PublicPricingResponse(
    string Currency, IReadOnlyList<SubscriptionPlanOffer> Plans, int? TrialDays,
    IReadOnlyList<PublicTierOffer> Tiers, int SessionWindowHours);

/// <summary>A tier as visitors see it: its monthly price, its usage as a multiple of Pro's and its periods
/// (Free has price 0 and no periods).</summary>
public sealed record PublicTierOffer(
    SubscriptionTier Tier, decimal MonthlyPrice, decimal SessionMultiplier, decimal WeeklyMultiplier,
    IReadOnlyList<SubscriptionPlanOffer> Plans);

public sealed record SubscriptionPlanOffer(
    SubscriptionPlan Plan, int DurationMonths, decimal Amount, decimal? DiscountedAmount, int? DiscountPercent,
    string? PromotionName, DateTimeOffset? PromotionEndsAt);

public sealed record BillingPlanSettingResponse(SubscriptionPlan Plan, int DurationMonths, decimal Price, bool IsEnabled);

/// <summary>
/// Whose billing settings an admin reads or changes: the platform's (used by every tenant without its own) or the
/// current tenant's own.
/// </summary>
public enum BillingSettingsScope
{
    Platform,
    Tenant
}

/// <summary>
/// <see cref="BankTransferConfigured"/> says whether the API has the transfer account and webhook key; the
/// method is offered only when that is true and <see cref="BankTransferEnabled"/> is on. Card checkout likewise needs
/// <see cref="CardPaymentsConfigured"/> (Stripe keys) and <see cref="CardPaymentsEnabled"/>.
/// In the tenant scope, <see cref="IsTenantCustomized"/> false means the values shown are the platform's, in force
/// in this tenant until it customises its own.
/// </summary>
public sealed record BillingSettingsResponse(
    IReadOnlyList<BillingPlanSettingResponse> Plans, bool TrialEnabled, int TrialDays, string Currency,
    int Version, DateTimeOffset UpdatedAt, Guid? UpdatedByUserId, bool BankTransferEnabled = false,
    decimal VndPerUsd = 0, bool BankTransferConfigured = false,
    IReadOnlyList<BillingTierSettingResponse>? Tiers = null, int SixMonthsDiscountPercent = 0,
    int OneYearDiscountPercent = 0, BillingUsageLimitsSettings? Limits = null, BillingTaxSettings? Tax = null,
    IReadOnlyList<BillingMarginPreview>? Margins = null, BillingSettingsScope Scope = BillingSettingsScope.Platform,
    Guid? TenantId = null, bool IsTenantCustomized = false, bool CardPaymentsEnabled = true,
    bool CardPaymentsConfigured = false);

/// <summary>A paid tier's monthly price and whether it is sold.</summary>
public sealed record BillingTierSettingResponse(SubscriptionTier Tier, decimal MonthlyPrice, bool IsEnabled);

public sealed record BillingTierSettingRequest(SubscriptionTier Tier, decimal MonthlyPrice, bool IsEnabled);

/// <summary>
/// Chat usage limits, the same for every tier: a model-cost allowance per session and per week. Pro's allowance is in
/// USD; every tier's allowance is Pro's times its multipliers (Pro is 1).
/// </summary>
public sealed record BillingUsageLimitsSettings(
    int SessionWindowHours, decimal ProSessionBudgetUsd, decimal ProWeeklyBudgetUsd,
    IReadOnlyList<BillingTierAllowance> Allowances);

/// <summary>How many times Pro's allowance a tier gets per session and per week (Free 0.1, Max 5, Ultra 10 by
/// default). Pro is the base and is always 1.</summary>
public sealed record BillingTierAllowance(SubscriptionTier Tier, decimal SessionMultiplier, decimal WeeklyMultiplier);

/// <summary>Prices exclude tax. Stripe Tax adds it at card checkout; bank transfers add VAT at a fixed rate.</summary>
public sealed record BillingTaxSettings(bool StripeTaxEnabled, bool TransferVatEnabled, decimal TransferVatPercent);

/// <summary>
/// The worst case of a tier and period: the model cost per month if every weekly allowance is used, next to what
/// the account pays per month. <see cref="CostShare"/> is that cost as a share of the revenue.
/// </summary>
public sealed record BillingMarginPreview(
    SubscriptionTier Tier, SubscriptionPlan Plan, decimal RevenuePerMonth, decimal MaxModelCostPerMonth,
    decimal CostShare);

/// <summary><see cref="Price"/> is legacy and ignored: period prices come from the tiers and period discounts.</summary>
public sealed record BillingPlanSettingRequest(SubscriptionPlan Plan, decimal? Price, bool IsEnabled);

/// <summary>
/// Replaces prices, limits, tax and the trial offer when <see cref="Version"/> is still current.
/// <see cref="CardPaymentsEnabled"/> null keeps the current value (clients from before 2026-12-06 do not send it).
/// </summary>
public sealed record UpdateBillingSettingsRequest(
    IReadOnlyList<BillingPlanSettingRequest>? Plans, bool TrialEnabled, int TrialDays, int Version,
    bool BankTransferEnabled = false, decimal? VndPerUsd = null,
    IReadOnlyList<BillingTierSettingRequest>? Tiers = null, int SixMonthsDiscountPercent = 0,
    int OneYearDiscountPercent = 0, BillingUsageLimitsSettings? Limits = null, BillingTaxSettings? Tax = null,
    bool? CardPaymentsEnabled = null);

public enum BillingPromotionState
{
    Scheduled,
    Live,
    Ended,
    Inactive,
    LimitReached
}

public sealed record BillingPromotionResponse(
    Guid Id, BillingPromotionKind Kind, string Name, string? Code, int DiscountPercent,
    IReadOnlyList<SubscriptionPlan> Plans, DateTimeOffset StartsAt, DateTimeOffset? EndsAt, int? MaxRedemptions,
    int RedemptionCount, bool IsActive, BillingPromotionState State, int Version, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, Guid? TenantId = null);

public sealed record CreateBillingPromotionRequest(
    BillingPromotionKind Kind, string Name, string? Code, int DiscountPercent, IReadOnlyList<SubscriptionPlan>? Plans,
    DateTimeOffset StartsAt, DateTimeOffset? EndsAt, int? MaxRedemptions, bool IsActive);

/// <summary>Kind, code and percent cannot change once created, so a redeemed price stays explainable.</summary>
public sealed record UpdateBillingPromotionRequest(
    string Name, IReadOnlyList<SubscriptionPlan>? Plans, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    int? MaxRedemptions, bool IsActive, int Version);
