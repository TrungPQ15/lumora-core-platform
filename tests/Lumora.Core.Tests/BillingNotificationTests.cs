using System.Reflection;
using Lumora.Core.Application.Features.Billing.Notifications;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class BillingNotificationTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc);

    private static SubscriptionSnapshot Paid(SubscriptionTier tier, int days, SubscriptionTier? next = null,
        DateTime? nextAt = null, bool cancel = false, string? status = null) =>
        new(tier, Now.AddDays(days), next, nextAt, cancel, status);

    private static string[] Decide(SubscriptionSnapshot before, SubscriptionSnapshot after, BillingChangeSource source) =>
        BillingEmailRules.Decide(before, after, source).Select(e => e.Template).ToArray();

    [Fact]
    public void First_payment_activates_the_plan()
    {
        Assert.Equal([BillingEmailTemplates.PlanActivated],
            Decide(SubscriptionSnapshot.None, Paid(SubscriptionTier.Pro, 30), BillingChangeSource.Payment));
    }

    [Fact]
    public void Paying_again_while_active_renews()
    {
        var events = BillingEmailRules.Decide(Paid(SubscriptionTier.Pro, 3), Paid(SubscriptionTier.Pro, 33),
            BillingChangeSource.Payment);
        Assert.Equal(BillingEmailTemplates.PlanRenewed, Assert.Single(events).Template);
    }

    [Fact]
    public void Buying_the_next_period_of_another_tier_renews_with_that_tier()
    {
        var events = BillingEmailRules.Decide(Paid(SubscriptionTier.Pro, 3),
            Paid(SubscriptionTier.Pro, 33, SubscriptionTier.Max, Now.AddDays(3)), BillingChangeSource.Payment);
        var renewed = Assert.Single(events);
        Assert.Equal((BillingEmailTemplates.PlanRenewed, SubscriptionTier.Max), (renewed.Template, renewed.Tier));
    }

    [Fact]
    public void Upgrade_now_says_from_and_to()
    {
        var upgraded = Assert.Single(BillingEmailRules.Decide(Paid(SubscriptionTier.Pro, 10), Paid(SubscriptionTier.Ultra, 10),
            BillingChangeSource.PlanChange));
        Assert.Equal((BillingEmailTemplates.PlanUpgraded, SubscriptionTier.Ultra, SubscriptionTier.Pro),
            (upgraded.Template, upgraded.Tier, upgraded.PreviousTier));
    }

    [Fact]
    public void Downgrade_at_period_end_is_announced_with_its_date()
    {
        var at = Now.AddDays(10);
        var scheduled = Assert.Single(BillingEmailRules.Decide(Paid(SubscriptionTier.Max, 10),
            Paid(SubscriptionTier.Max, 10, SubscriptionTier.Pro, at), BillingChangeSource.PlanChange));
        Assert.Equal((BillingEmailTemplates.PlanChangeScheduled, SubscriptionTier.Pro, SubscriptionTier.Max, at),
            (scheduled.Template, scheduled.Tier, scheduled.PreviousTier, scheduled.EffectiveAt));
    }

    [Fact]
    public void Stripe_cancel_and_failed_payment_are_announced_once()
    {
        Assert.Equal([BillingEmailTemplates.PlanCanceled],
            Decide(Paid(SubscriptionTier.Pro, 10), Paid(SubscriptionTier.Pro, 10, cancel: true), BillingChangeSource.Recurring));
        Assert.Equal([BillingEmailTemplates.PaymentFailed],
            Decide(Paid(SubscriptionTier.Pro, 10, status: "active"), Paid(SubscriptionTier.Pro, 10, status: "past_due"),
                BillingChangeSource.Recurring));
        // a repeated webhook changes nothing, so nothing is sent again
        Assert.Empty(Decide(Paid(SubscriptionTier.Pro, 10, cancel: true, status: "past_due"),
            Paid(SubscriptionTier.Pro, 10, cancel: true, status: "past_due"), BillingChangeSource.Recurring));
    }

    [Fact]
    public void Admin_changes_say_granted_or_ended_never_purchased()
    {
        Assert.Equal([BillingEmailTemplates.PlanGranted],
            Decide(SubscriptionSnapshot.None, Paid(SubscriptionTier.Pro, 30), BillingChangeSource.AdminGrant));
        Assert.Equal([BillingEmailTemplates.PlanGranted],
            Decide(Paid(SubscriptionTier.Pro, 30), Paid(SubscriptionTier.Pro, 60), BillingChangeSource.AdminGrant));
        var ended = Assert.Single(BillingEmailRules.Decide(Paid(SubscriptionTier.Max, 30), SubscriptionSnapshot.None,
            BillingChangeSource.AdminGrant));
        Assert.Equal((BillingEmailTemplates.PlanExpired, SubscriptionTier.Max), (ended.Template, ended.Tier));
        Assert.Empty(Decide(Paid(SubscriptionTier.Pro, 30), Paid(SubscriptionTier.Pro, 30), BillingChangeSource.AdminGrant));
    }

    [Fact]
    public void Values_name_the_person_workspace_dates_and_billing_page()
    {
        var subscription = new SubscriptionEntity(Guid.NewGuid(), Guid.NewGuid());
        subscription.Grant(SubscriptionTier.Pro, SubscriptionPlan.OneMonth, new DateTime(2027, 1, 6, 16, 59, 0, DateTimeKind.Utc), Now);
        var values = BillingEmailValues.Build(new BillingEmailEvent(BillingEmailTemplates.PlanActivated, SubscriptionTier.Pro),
            subscription, new UserEntity { Email = "rider@bikerental.example", FirstName = " Lan " },
            new TenantEntity { Name = "bike-rental", DisplayName = "Bike Rental Co" }, "https://app.example.test");

        Assert.Equal("Lan", values["recipient_name"]);
        Assert.Equal("Bike Rental Co", values["workspace_name"]);
        Assert.Equal("Pro", values["tier"]);
        Assert.Equal("2027-01-06 16:59 UTC", values["expires_at"]);
        Assert.Equal("https://app.example.test/billing", values["billing_url"]);
        var definition = EmailTemplateCatalog.Find(BillingEmailTemplates.PlanActivated)!;
        Assert.Empty(EmailTemplateRendering.MissingValues(definition, values));
    }

    [Fact]
    public async Task Reminder_job_skips_auto_renewing_plans_and_never_repeats()
    {
        var tenantId = Guid.NewGuid();
        var manual = Ending(tenantId, "manual@bikerental.example", Now.AddDays(2));
        var stripe = Ending(tenantId, "stripe@bikerental.example", Now.AddDays(2));
        typeof(SubscriptionEntity).GetProperty(nameof(SubscriptionEntity.StripeSubscriptionId))!.SetValue(stripe, "sub_1");
        var remindedAlready = Ending(tenantId, "again@bikerental.example", Now.AddDays(1));
        var ended = Ending(tenantId, "ended@bikerental.example", Now.AddDays(-1), createdDaysBefore: 40);
        var endedByAdmin = Ending(tenantId, "admin@bikerental.example", Now.AddHours(-2), createdDaysBefore: 40);
        var log = new List<(string Template, string Email)>
        {
            (BillingEmailTemplates.ExpiringSoon, remindedAlready.User.Email),
            (BillingEmailTemplates.PlanExpired, endedByAdmin.User.Email)
        };
        var sent = new List<(string Template, string Email)>();

        var subscriptions = Stub<ISubscriptionRepository>((method, args) =>
        {
            var from = (DateTime)args![0]!;
            IReadOnlyList<SubscriptionEntity> items = from >= Now ? [manual, stripe, remindedAlready] : [ended, endedByAdmin];
            return Task.FromResult(items);
        });
        var tenants = Stub<ITenantRepository>((_, _) => Task.FromResult<TenantEntity?>(new TenantEntity { Name = "bike" }));
        var deliveries = Stub<IEmailSettingsRepository>((_, args) =>
        {
            var query = (EmailDeliveryQuery)args![0]!;
            var count = log.Count(entry => entry.Template == query.EventKey && entry.Email == query.Search);
            return Task.FromResult(new EmailDeliveryCounts(count, 0, 0));
        });
        var dispatcher = Stub<IEmailDispatcher>((_, args) =>
        {
            sent.Add(((string)args![0]!, (string)args[2]!));
            log.Add(sent[^1]);
            return Task.FromResult(new EmailDispatchResult(EmailDispatchOutcome.Sent));
        });
        var delivery = Stub<IEmailDeliveryService>((method, _) =>
            method.Name == "get_PublicWebBaseUrl" ? "https://app.example.test" : throw new NotSupportedException(method.Name));
        var job = new BillingRemindersJob(subscriptions, tenants, deliveries, dispatcher, delivery, new FixedClock(Now));
        var context = new JobRunContext(Guid.NewGuid(), BillingRemindersJob.Definition.Key, JobRunTrigger.Schedule, Now);

        var first = await job.RunAsync(context, CancellationToken.None);
        Assert.Equal(
            [(BillingEmailTemplates.ExpiringSoon, "manual@bikerental.example"), (BillingEmailTemplates.PlanExpired, "ended@bikerental.example")],
            sent);
        Assert.Equal("Sent 2", first.Output);

        sent.Clear();
        var second = await job.RunAsync(context, CancellationToken.None);
        Assert.Empty(sent);
        Assert.Equal("Nothing to do", second.Output);
        Assert.Equal(JobOutputs.Nothing, second.OutputKind);
    }

    private static SubscriptionEntity Ending(Guid tenantId, string email, DateTime expiresAt, int createdDaysBefore = 30)
    {
        var subscription = new SubscriptionEntity(Guid.NewGuid(), tenantId);
        typeof(SubscriptionEntity).GetProperty(nameof(SubscriptionEntity.CreatedAt))!.SetValue(subscription,
            Now.AddDays(-createdDaysBefore));
        subscription.Grant(SubscriptionTier.Pro, SubscriptionPlan.OneMonth, expiresAt, Now.AddDays(-createdDaysBefore));
        subscription.User = new UserEntity { Id = subscription.UserId, Email = email, FirstName = "Lan" };
        return subscription;
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var stub = DispatchProxy.Create<T, MethodStub>();
        ((MethodStub)(object)stub).Handler = handler;
        return stub;
    }

    public class MethodStub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Handler { get; set; } = (_, _) => null;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args);
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
