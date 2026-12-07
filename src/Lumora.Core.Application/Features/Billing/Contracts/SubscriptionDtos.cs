using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.DTOs;

/// <summary>
/// The server-authoritative offer for a new subscription. <see cref="Amount"/> is the regular price of every
/// period; <see cref="DiscountedAmount"/> is the first period during a live campaign; <see cref="TrialDays"/> is set
/// when the caller can start a free trial.
/// </summary>
public sealed record SubscriptionPlanResponse(
    SubscriptionPlan Plan, int DurationMonths, decimal Amount, string Currency,
    decimal? DiscountedAmount = null, int? DiscountPercent = null, string? PromotionName = null,
    DateTimeOffset? PromotionEndsAt = null, int? TrialDays = null,
    SubscriptionTier Tier = SubscriptionTier.Pro, int PeriodDiscountPercent = 0);

public sealed record SubscriptionResponse
{
    public Guid UserId { get; init; }
    public SubscriptionPlan? Plan { get; init; }
    public bool IsActive { get; init; }
    public DateTime? ExpiresAt { get; init; }
    public DateTime? UpdatedAt { get; init; }
    public string? Provider { get; init; }
    public string? BillingStatus { get; init; }
    public bool CancelAtPeriodEnd { get; init; }
    public bool CanManageBilling { get; init; }
    /// <summary>The tier in force now: Free without paid access.</summary>
    public SubscriptionTier Tier { get; init; }
    /// <summary>A tier booked to take over at <see cref="ScheduledTierAt"/> (a downgrade or the next paid period).</summary>
    public SubscriptionTier? ScheduledTier { get; init; }
    public DateTime? ScheduledTierAt { get; init; }
    /// <summary>How the current access was paid: Stripe, BankTransfer, Manual or Simulated.</summary>
    public string? AccessMethod { get; init; }
}

public sealed record StartUpgradeRequest
{
    public SubscriptionPlan? Plan { get; init; }
    /// <summary>The paid tier to buy; Pro when omitted (older clients).</summary>
    public SubscriptionTier? Tier { get; init; }
    /// <summary>Optional coupon code; checkout only. Ignored by the legacy upgrade simulation.</summary>
    public string? CouponCode { get; init; }
}

public sealed record PaymentResponse
{
    public Guid PaymentId { get; init; }
    public string IdempotencyKey { get; init; } = string.Empty;
    public SubscriptionPlan Plan { get; init; }
    public decimal Amount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public PaymentStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string? FailureReason { get; init; }
}

public sealed record CompletePaymentRequest
{
    public bool? Succeed { get; init; }
    public string? FailureReason { get; init; }
}
