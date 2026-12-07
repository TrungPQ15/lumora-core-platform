using Lumora.Core.Application.DTOs;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Contracts;

/// <summary>One paid tier as sold now: its monthly price and its periods.</summary>
public sealed record SubscriptionTierOffer(
    SubscriptionTier Tier, decimal MonthlyAmount, IReadOnlyList<SubscriptionPlanResponse> Plans);

/// <summary>
/// Everything the billing page needs to show the tiers. Prices exclude tax. <see cref="Allowances"/> lists every
/// tier, Free included, as a multiple of Pro's usage.
/// </summary>
public sealed record SubscriptionOffersResponse(
    string Currency, bool PricesExcludeTax, int SessionWindowHours, IReadOnlyList<SubscriptionTierOffer> Tiers,
    IReadOnlyList<BillingTierAllowance> Allowances, int? TrialDays);

/// <summary>Share of an allowance used, 0–100 (it may pass 100 when the last message ran over).</summary>
public sealed record UsageWindowResponse(decimal UsedPercent, DateTime? ResetsAt);

/// <summary>
/// The caller's chat usage of the session and the week, the same for every tier. A window with no
/// <see cref="UsageWindowResponse.ResetsAt"/> starts with the next message.
/// </summary>
public sealed record UsageResponse(
    SubscriptionTier Tier, bool LimitReached, DateTime? AvailableAgainAt, UsageWindowResponse Session,
    UsageWindowResponse Weekly);

public sealed record ChangeSubscriptionRequest
{
    public SubscriptionTier? Tier { get; init; }
    /// <summary>The billing period; the current one when omitted.</summary>
    public SubscriptionPlan? Plan { get; init; }
}

public enum SubscriptionChangeKind
{
    /// <summary>Applies now; the difference for the rest of the period is charged.</summary>
    Upgrade,
    /// <summary>Applies when the current period ends; nothing is charged now.</summary>
    Downgrade
}

/// <summary>
/// What a plan change does before it is made. <see cref="Method"/> is Stripe (charged to the card) or BankTransfer
/// (paid with a transfer of <see cref="AmountDueNowVnd"/>, VAT included when enabled).
/// </summary>
public sealed record SubscriptionChangePreviewResponse(
    SubscriptionChangeKind Kind, SubscriptionTier Tier, SubscriptionPlan Plan, decimal AmountDueNow, string Currency,
    DateTime EffectiveAt, string Method, decimal? AmountDueNowVnd = null);

/// <summary>
/// Sets a user's plan by hand. A paid tier needs <see cref="ExpiresAt"/>; <see cref="SubscriptionTier.Free"/> ends
/// paid access now. <see cref="Reason"/> is required and kept with the grant.
/// </summary>
public sealed record GrantSubscriptionRequest(
    Guid? UserId, string? Email, SubscriptionTier Tier, SubscriptionPlan? Plan, DateTime? ExpiresAt,
    decimal? AmountReceived, string? Currency, string Reason);

public sealed record SubscriberQuery
{
    public string? Search { get; init; }
    public SubscriptionTier? Tier { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 25;
}

/// <summary>An account with paid access now or before. <see cref="AccessMethod"/> says how it was paid.</summary>
public sealed record SubscriberResponse(
    Guid UserId, string Email, string? FullName, SubscriptionTier Tier, SubscriptionPlan Plan, DateTime ExpiresAt,
    bool IsActive, string AccessMethod, SubscriptionTier? ScheduledTier, DateTime? ScheduledTierAt,
    bool CancelAtPeriodEnd, DateTime UpdatedAt);

/// <summary>
/// <see cref="Total"/> counts the accounts of the chosen filter; <see cref="Counts"/> counts every filter for the same
/// search.
/// </summary>
public sealed record SubscriberListResponse(IReadOnlyList<SubscriberResponse> Items, int Total, int Page, int PageSize,
    SubscriberCounts Counts);

/// <summary>Accounts in each tier now; <see cref="Ended"/> had paid access before.</summary>
public sealed record SubscriberCounts(int All, int Pro, int Max, int Ultra, int Ended);

/// <summary>One payment or grant in an account's history.</summary>
public sealed record SubscriberPaymentResponse(
    Guid PaymentId, string Method, SubscriptionTier Tier, SubscriptionPlan Plan, bool IsUpgrade, decimal Amount,
    string Currency, PaymentStatus Status, DateTime CreatedAt, string? Note, string? RecordedBy);
