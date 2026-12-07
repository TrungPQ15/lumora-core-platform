using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Notifications;

/// <summary>What changed a subscription, which decides the wording (an admin's change is never a "purchase").</summary>
public enum BillingChangeSource
{
    /// <summary>A one-off payment: bank transfer or the simulated checkout.</summary>
    Payment,
    /// <summary>A Stripe subscription: checkout, renewal, cancellation, failed payment.</summary>
    Recurring,
    /// <summary>The person changed tier (upgrade now or a downgrade at the period end).</summary>
    PlanChange,
    /// <summary>An admin set the plan by hand.</summary>
    AdminGrant
}

/// <summary>The parts of a subscription the billing emails compare, copied before a change is applied.</summary>
public sealed record SubscriptionSnapshot(
    SubscriptionTier Tier,
    DateTime ExpiresAt,
    SubscriptionTier? ScheduledTier,
    DateTime? ScheduledTierAt,
    bool CancelAtPeriodEnd,
    string? BillingStatus)
{
    public static readonly SubscriptionSnapshot None = new(SubscriptionTier.Free, DateTime.MinValue, null, null, false, null);

    public static SubscriptionSnapshot Of(SubscriptionEntity? subscription, DateTime now) => subscription is null
        ? None
        : new(subscription.TierAt(now), subscription.ExpiresAt, subscription.ScheduledTier, subscription.ScheduledTierAt,
            subscription.CancelAtPeriodEnd, subscription.BillingStatus);
}

/// <summary>One billing email to send: its template and the tiers and time it talks about.</summary>
public sealed record BillingEmailEvent(
    string Template,
    SubscriptionTier Tier,
    SubscriptionTier? PreviousTier = null,
    DateTime? EffectiveAt = null);

/// <summary>Turns a before/after pair into the emails the subscriber should get (none when nothing they care about changed).</summary>
public static class BillingEmailRules
{
    private static readonly string[] FailingStatuses = ["past_due", "unpaid"];

    public static IReadOnlyList<BillingEmailEvent> Decide(SubscriptionSnapshot before, SubscriptionSnapshot after,
        BillingChangeSource source)
    {
        var events = new List<BillingEmailEvent>();
        var wasPaid = before.Tier != SubscriptionTier.Free;
        var isPaid = after.Tier != SubscriptionTier.Free;

        if (source == BillingChangeSource.AdminGrant)
        {
            if (isPaid && (!wasPaid || before.Tier != after.Tier || before.ExpiresAt != after.ExpiresAt))
                events.Add(new(BillingEmailTemplates.PlanGranted, after.Tier));
            else if (wasPaid && !isPaid)
                events.Add(new(BillingEmailTemplates.PlanExpired, before.Tier));
            return events;
        }

        if (!wasPaid && isPaid)
        {
            events.Add(new(BillingEmailTemplates.PlanActivated, after.Tier));
        }
        else if (wasPaid && !isPaid)
        {
            events.Add(new(BillingEmailTemplates.PlanExpired, before.Tier));
        }
        else if (wasPaid && isPaid)
        {
            if (after.Tier > before.Tier)
                events.Add(new(BillingEmailTemplates.PlanUpgraded, after.Tier, before.Tier));
            else if (after.ExpiresAt > before.ExpiresAt.AddMinutes(1))
                // A period of another tier bought while access runs starts when the current one ends.
                events.Add(new(BillingEmailTemplates.PlanRenewed, after.ScheduledTier ?? after.Tier));
            else if (after.ScheduledTier is { } next && after.ScheduledTierAt is { } at &&
                     (next != before.ScheduledTier || at != before.ScheduledTierAt))
                events.Add(new(BillingEmailTemplates.PlanChangeScheduled, next, after.Tier, at));
        }

        if (isPaid && !before.CancelAtPeriodEnd && after.CancelAtPeriodEnd)
            events.Add(new(BillingEmailTemplates.PlanCanceled, after.Tier));
        if (!IsFailing(before.BillingStatus) && IsFailing(after.BillingStatus))
            events.Add(new(BillingEmailTemplates.PaymentFailed, isPaid ? after.Tier : before.Tier));
        return events;
    }

    public static bool IsFailing(string? status) => status is not null && FailingStatuses.Contains(status);

    /// <summary>Stripe renews by itself unless the person cancelled; every other way of paying ends on its date.</summary>
    public static bool RenewsAutomatically(SubscriptionEntity subscription) =>
        subscription.StripeSubscriptionId is not null && !subscription.CancelAtPeriodEnd &&
        subscription.BillingStatus is not ("canceled" or "incomplete_expired");
}
