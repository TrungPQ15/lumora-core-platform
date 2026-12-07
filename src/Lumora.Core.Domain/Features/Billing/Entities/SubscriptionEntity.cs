using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class SubscriptionEntity
{
    private SubscriptionEntity()
    {
    }

    /// <summary>A subscription belongs to one account in one tenant: paid access in one tenant does not count in another.</summary>
    public SubscriptionEntity(Guid userId, Guid tenantId)
    {
        UserId = userId;
        TenantId = tenantId;
        BillingTenantId = tenantId;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid UserId { get; private set; }
    /// <summary>The tenant where this access applies.</summary>
    public Guid TenantId { get; private set; }
    public SubscriptionPlan Plan { get; private set; } = SubscriptionPlan.OneMonth;
    /// <summary>The paid tier while <see cref="ExpiresAt"/> is in the future; rows from before tiers are Pro.</summary>
    public SubscriptionTier Tier { get; private set; } = SubscriptionTier.Pro;
    /// <summary>A lower tier (or a tier bought for the next period) that takes over at <see cref="ScheduledTierAt"/>.</summary>
    public SubscriptionTier? ScheduledTier { get; private set; }
    public DateTime? ScheduledTierAt { get; private set; }
    /// <summary>How the current access was obtained, for display; Stripe access is also told by its ids.</summary>
    public PaymentMethod? AccessMethod { get; private set; }
    public DateTime ExpiresAt { get; private set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; private set; } = DateTime.UtcNow;
    public Guid? BillingTenantId { get; private set; }
    public string? StripeCustomerId { get; private set; }
    public string? StripeSubscriptionId { get; private set; }
    public string? BillingStatus { get; private set; }
    public bool CancelAtPeriodEnd { get; private set; }
    public string? CheckoutSessionId { get; private set; }
    public string? CheckoutRequestKey { get; private set; }
    public SubscriptionPlan? CheckoutPlan { get; private set; }
    public SubscriptionTier? CheckoutTier { get; private set; }
    /// <summary>When this account started its one Stripe trial; a trial is offered only while null.</summary>
    public DateTime? TrialUsedAt { get; private set; }

    public bool IsActive => ExpiresAt > DateTime.UtcNow;

    /// <summary>The tier in force at <paramref name="now"/>: Free once access has ended.</summary>
    public SubscriptionTier TierAt(DateTime now) =>
        !HasAccessAt(now) ? SubscriptionTier.Free
        : ScheduledTier is { } next && ScheduledTierAt is { } at && at <= now ? next
        : Tier;

    /// <summary>
    /// Paid access runs until <see cref="ExpiresAt"/>. A row created for a checkout starts with
    /// <see cref="ExpiresAt"/> at its creation time, which is not access.
    /// </summary>
    private bool HasAccessAt(DateTime now) => ExpiresAt > now && ExpiresAt > CreatedAt.AddSeconds(1);

    /// <summary>True once the account has had paid or trial access, which rules out a new trial.</summary>
    public bool HasEverHadAccess => TrialUsedAt is not null || StripeSubscriptionId is not null ||
        ExpiresAt > CreatedAt.AddMinutes(1);

    public void MarkTrialUsed(DateTime now)
    {
        TrialUsedAt ??= now;
        UpdatedAt = now;
    }

    public UserEntity User { get; set; } = null!;

    public void SetBillingCustomer(Guid tenantId, string customerId)
    {
        BillingTenantId = tenantId;
        StripeCustomerId = customerId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void SetCheckout(string sessionId, string requestKey, SubscriptionPlan plan,
        SubscriptionTier tier = SubscriptionTier.Pro)
    {
        CheckoutSessionId = sessionId;
        CheckoutRequestKey = requestKey;
        CheckoutPlan = plan;
        CheckoutTier = tier;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// Applies the Stripe subscription. <paramref name="scheduledTierAt"/> in the future means a downgrade to
    /// <paramref name="tier"/> was booked for the end of the period, so <paramref name="previousTier"/> stays in force
    /// until then.
    /// </summary>
    public void SynchronizeRecurring(string subscriptionId, SubscriptionPlan plan,
        string status, bool cancelAtPeriodEnd, DateTime? paidThrough,
        SubscriptionTier tier = SubscriptionTier.Pro, SubscriptionTier? previousTier = null,
        DateTime? scheduledTierAt = null)
    {
        var now = DateTime.UtcNow;
        StripeSubscriptionId = subscriptionId;
        BillingStatus = status;
        CancelAtPeriodEnd = cancelAtPeriodEnd;
        if (paidThrough.HasValue && paidThrough.Value > ExpiresAt)
        {
            ExpiresAt = paidThrough.Value;
        }
        if (paidThrough.HasValue)
        {
            Plan = plan;
            AccessMethod = null;
            if (previousTier is { } current && scheduledTierAt is { } at && at > now)
            {
                Tier = current;
                ScheduledTier = tier;
                ScheduledTierAt = at;
            }
            else
            {
                Tier = tier;
                ScheduledTier = null;
                ScheduledTierAt = null;
            }
        }
        UpdatedAt = now;
    }

    /// <summary>
    /// Adds one paid period of <paramref name="tier"/>. While access is still running the period is appended, and a
    /// different tier takes over only when the current period ends.
    /// </summary>
    public void ActivateOrExtend(
      SubscriptionPlan plan,
      int durationInMonths,
      DateTime now,
      SubscriptionTier tier = SubscriptionTier.Pro,
      PaymentMethod? method = null)
    {
        var active = HasAccessAt(now);
        var startAt = active ? ExpiresAt : now;
        var current = TierAt(now);

        if (active && current != tier)
        {
            Tier = current;
            ScheduledTier = tier;
            ScheduledTierAt = startAt;
        }
        else
        {
            Tier = tier;
            ScheduledTier = null;
            ScheduledTierAt = null;
        }

        Plan = plan;
        ExpiresAt = startAt.AddMonths(durationInMonths);
        AccessMethod = method;
        UpdatedAt = now;
    }

    /// <summary>Books <paramref name="tier"/> to take over at <paramref name="at"/> (a downgrade at the period end).</summary>
    public void ScheduleTier(SubscriptionTier tier, DateTime at, DateTime now)
    {
        Tier = TierAt(now) is var current && current != SubscriptionTier.Free ? current : Tier;
        ScheduledTier = tier;
        ScheduledTierAt = at;
        UpdatedAt = now;
    }

    /// <summary>A paid upgrade for the rest of the current period: the new tier applies now, the end date stays.</summary>
    public void UpgradeTierNow(SubscriptionTier tier, DateTime now)
    {
        Tier = tier;
        ScheduledTier = null;
        ScheduledTierAt = null;
        UpdatedAt = now;
    }

    /// <summary>
    /// Sets access by hand. <see cref="SubscriptionTier.Free"/> ends paid access now; any other tier runs until
    /// <paramref name="expiresAt"/>.
    /// </summary>
    public void Grant(SubscriptionTier tier, SubscriptionPlan plan, DateTime expiresAt, DateTime now)
    {
        ScheduledTier = null;
        ScheduledTierAt = null;
        UpdatedAt = now;
        AccessMethod = PaymentMethod.Manual;
        if (tier == SubscriptionTier.Free)
        {
            ExpiresAt = now;
            return;
        }

        Tier = tier;
        Plan = plan;
        ExpiresAt = expiresAt;
    }
}
