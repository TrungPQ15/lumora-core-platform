using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Billing.Notifications;

/// <summary>Configuration section <c>Billing:Reminders</c>.</summary>
public sealed class BillingReminderOptions
{
    public const string SectionName = "Billing:Reminders";
    public const int DefaultReminderDays = 3;
    public const int DefaultExpiredLookbackDays = 3;
    /// <summary>Days before a plan ends that its subscriber is reminded (1 to 30).</summary>
    public int ReminderDays { get; set; } = DefaultReminderDays;
    /// <summary>Days after a plan ended that a "plan ended" email may still go out (1 to 30).</summary>
    public int ExpiredLookbackDays { get; set; } = DefaultExpiredLookbackDays;

    public int Days => Math.Clamp(ReminderDays, 1, 30);
    public int LookbackDays => Math.Clamp(ExpiredLookbackDays, 1, 30);
}

/// <summary>
/// Hourly: emails subscribers whose plan ends within <see cref="ReminderDays"/> days and will not renew by itself, and
/// those whose plan ended in the last <see cref="ExpiredLookbackDays"/> days. The delivery log says what was already
/// sent, so a run can repeat safely (no extra table).
/// </summary>
public sealed class BillingRemindersJob(
    ISubscriptionRepository subscriptions,
    ITenantRepository tenants,
    IEmailSettingsRepository deliveries,
    IEmailDispatcher dispatcher,
    IEmailDeliveryService delivery,
    TimeProvider clock,
    IOptions<BillingReminderOptions>? options = null) : ILumoraJob
{
    public int ReminderDays { get; } = options?.Value.Days ?? BillingReminderOptions.DefaultReminderDays;
    public int ExpiredLookbackDays { get; } = options?.Value.LookbackDays ?? BillingReminderOptions.DefaultExpiredLookbackDays;
    public const int BatchSize = 200;

    public static readonly JobDefinition Definition = new(
        "billing.send-reminders", "billing", "Billing", "Send plan reminders",
        "Emails subscribers whose plan ends within the days set in Billing:Reminders and does not renew by itself, and those whose plan has just ended.",
        "15 * * * *", 15);

    public async Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var sent = 0;
        var tenantCache = new Dictionary<Guid, TenantEntity?>();

        foreach (var subscription in await subscriptions.ListEndingBetweenAsync(now, now.AddDays(ReminderDays), BatchSize,
                     cancellationToken))
        {
            var tier = subscription.TierAt(now);
            if (tier == SubscriptionTier.Free || BillingEmailRules.RenewsAutomatically(subscription)) continue;
            // One reminder per period: none sent since the reminder window of this end date opened.
            if (await AlreadySentAsync(subscription, [BillingEmailTemplates.ExpiringSoon],
                    subscription.ExpiresAt.AddDays(-ReminderDays - 1), cancellationToken)) continue;
            sent += await SendAsync(new(BillingEmailTemplates.ExpiringSoon, tier), subscription, tenantCache, cancellationToken);
        }

        foreach (var subscription in await subscriptions.ListEndingBetweenAsync(now.AddDays(-ExpiredLookbackDays), now,
                     BatchSize, cancellationToken))
        {
            // An admin who ended the plan already sent "plan ended" through the notifier.
            if (await AlreadySentAsync(subscription, [BillingEmailTemplates.PlanExpired],
                    subscription.ExpiresAt.AddMinutes(-5), cancellationToken)) continue;
            sent += await SendAsync(new(BillingEmailTemplates.PlanExpired, subscription.Tier), subscription, tenantCache,
                cancellationToken);
        }

        return CoreJobs.Counted(JobOutputs.Sent, sent);
    }

    private async Task<bool> AlreadySentAsync(SubscriptionEntity subscription, string[] templates, DateTime since,
        CancellationToken cancellationToken)
    {
        foreach (var template in templates)
        {
            var counts = await deliveries.CountDeliveriesAsync(new EmailDeliveryQuery(subscription.TenantId, null, template,
                subscription.User.Email, since, null), cancellationToken);
            if (counts.Sent + counts.Failed + counts.Skipped > 0) return true;
        }
        return false;
    }

    private async Task<int> SendAsync(BillingEmailEvent billingEvent, SubscriptionEntity subscription,
        Dictionary<Guid, TenantEntity?> tenantCache, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(subscription.User.Email)) return 0;
        if (!tenantCache.TryGetValue(subscription.TenantId, out var tenant))
            tenantCache[subscription.TenantId] = tenant = await tenants.GetByIdAsync(subscription.TenantId, cancellationToken);
        var values = BillingEmailValues.Build(billingEvent, subscription, subscription.User, tenant, delivery.PublicWebBaseUrl);
        var result = await dispatcher.SendAsync(billingEvent.Template, subscription.TenantId, subscription.User.Email, values,
            cancellationToken);
        return result.Outcome == EmailDispatchOutcome.Sent ? 1 : 0;
    }
}
