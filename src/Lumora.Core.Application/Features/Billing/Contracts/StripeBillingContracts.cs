using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Contracts;

/// <summary>Availability of hosted Stripe test checkout.</summary>
public sealed record BillingCheckoutConfigResponse(string Provider, bool IsTestMode, bool IsConfigured);

/// <summary>A hosted checkout session. No card data passes through Lumora.</summary>
public sealed record BillingCheckoutResponse(string SessionId, string Url, DateTimeOffset ExpiresAt);

/// <summary>A short-lived link to the customer's Stripe billing portal.</summary>
public sealed record BillingPortalResponse(string Url);

/// <summary>Identifies a checkout session to verify against Stripe after returning.</summary>
public sealed record ConfirmCheckoutRequest
{
    public string SessionId { get; init; } = string.Empty;
}

public sealed record ProviderCheckout(
    string SessionId, string CustomerId, string? SubscriptionId,
    string Status, string? Url, DateTimeOffset ExpiresAt);

/// <summary>
/// What Lumora asks Stripe to sell: the plan's recurring price, an optional lower first period and an optional
/// trial. The amounts and redemption are also written to the subscription metadata so synchronization can check
/// what was paid without depending on the current catalog.
/// </summary>
public sealed record ProviderCheckoutRequest(
    string CustomerId, SubscriptionPlan Plan, int DurationMonths, decimal RecurringAmount, decimal FirstPeriodAmount,
    int? TrialDays, Guid? RedemptionId, string IdempotencyKey, SubscriptionTier Tier = SubscriptionTier.Pro,
    bool AutomaticTax = false);

/// <summary>
/// Moves a Stripe subscription to another tier or period. <see cref="Immediate"/> (an upgrade) charges the prorated
/// difference now and fails without changing anything when the card is declined; otherwise the new price starts with
/// the next renewal and <see cref="PreviousTier"/> stays in force until the period ends.
/// </summary>
public sealed record ProviderSubscriptionChange(
    string SubscriptionId, SubscriptionTier Tier, SubscriptionPlan Plan, int DurationMonths, decimal RecurringAmount,
    bool Immediate, SubscriptionTier PreviousTier, bool AutomaticTax, string IdempotencyKey);

/// <summary>
/// The Stripe subscription as Lumora sees it. <see cref="RecurringAmount"/> is its price per period;
/// <see cref="FirstPeriodAmount"/>, <see cref="TrialDays"/> and <see cref="RedemptionId"/> come from metadata that
/// only Lumora's secret key can write.
/// </summary>
public sealed record ProviderSubscription(
    string SubscriptionId, string CustomerId, SubscriptionPlan Plan,
    string Status, bool CancelAtPeriodEnd, string? PaidInvoiceId,
    DateTime? PaidThrough, decimal AmountPaid, string Currency,
    decimal RecurringAmount = 0m, decimal? FirstPeriodAmount = null, int TrialDays = 0, Guid? RedemptionId = null,
    SubscriptionTier Tier = SubscriptionTier.Pro, SubscriptionTier? PreviousTier = null, DateTime? TierChangeAt = null,
    string? LatestInvoiceReason = null);

public sealed record ProviderBillingEvent(string EventId, string CustomerId, string? SubscriptionId);
