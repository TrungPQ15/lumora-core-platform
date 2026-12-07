using System.Globalization;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Billing.Notifications;

/// <summary>One billing email to render and send after the change that caused it is saved.</summary>
public sealed record BillingEmail(string Template, Guid TenantId, Guid UserId, string Recipient,
    IReadOnlyDictionary<string, string> Values);

/// <summary>
/// Sends billing emails in the background, so a webhook or a checkout never waits for the mail server. An email that
/// cannot be queued is logged and dropped; the change itself is already saved.
/// </summary>
public interface IBillingEmailOutbox
{
    bool TryEnqueue(BillingEmail email);
}

/// <summary>Tells the subscriber by email when their plan changes. Call after the change is committed; never fails it.</summary>
public interface IBillingNotifier
{
    Task SubscriptionChangedAsync(SubscriptionSnapshot before, SubscriptionEntity after, BillingChangeSource source,
        CancellationToken cancellationToken);
}

public sealed class BillingNotifier(
    IUserRepository users,
    ITenantRepository tenants,
    IBillingEmailOutbox outbox,
    IEmailDeliveryService delivery,
    TimeProvider clock,
    ILogger<BillingNotifier> logger) : IBillingNotifier
{
    public async Task SubscriptionChangedAsync(SubscriptionSnapshot before, SubscriptionEntity after,
        BillingChangeSource source, CancellationToken cancellationToken)
    {
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var events = BillingEmailRules.Decide(before, SubscriptionSnapshot.Of(after, now), source);
            if (events.Count == 0) return;
            var user = await users.GetByIdAsync(after.UserId, cancellationToken);
            if (user is null || string.IsNullOrWhiteSpace(user.Email)) return;
            var tenant = await tenants.GetByIdAsync(after.TenantId, cancellationToken);
            foreach (var billingEvent in events)
            {
                var values = BillingEmailValues.Build(billingEvent, after, user, tenant, delivery.PublicWebBaseUrl);
                outbox.TryEnqueue(new BillingEmail(billingEvent.Template, after.TenantId, after.UserId, user.Email, values));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Billing email for a {Source} change failed. UserId={UserId}, TenantId={TenantId}, ErrorType={ErrorType}",
                source, after.UserId, after.TenantId, exception.GetType().Name);
        }
    }
}

/// <summary>The values every billing template gets.</summary>
public static class BillingEmailValues
{
    public const string BillingPath = "/billing";

    public static Dictionary<string, string> Build(BillingEmailEvent billingEvent, SubscriptionEntity subscription,
        UserEntity user, TenantEntity? tenant, string? webBaseUrl) => new()
        {
            ["recipient_name"] = string.IsNullOrWhiteSpace(user.FirstName) ? user.Email : user.FirstName!.Trim(),
            ["workspace_name"] = tenant?.DisplayName ?? tenant?.Name ?? "Lumora",
            ["tier"] = billingEvent.Tier.ToString(),
            ["previous_tier"] = (billingEvent.PreviousTier ?? SubscriptionTier.Free).ToString(),
            ["expires_at"] = Format(subscription.ExpiresAt),
            ["effective_at"] = Format(billingEvent.EffectiveAt ?? subscription.ExpiresAt),
            ["billing_url"] = Uri.TryCreate(webBaseUrl, UriKind.Absolute, out var origin)
            ? new Uri(origin, BillingPath).AbsoluteUri
            : BillingPath
        };

    public static string Format(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
