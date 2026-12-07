using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Features.Billing.Options;
using Lumora.Core.Infrastructure.Features.Billing.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class RecurringBillingServiceTests
{
    [Fact]
    public async Task Checkout_replay_returns_open_session_without_creating_another()
    {
        var fixture = new Fixture();
        var first = await fixture.CheckoutAsync(SubscriptionPlan.SixMonths, "key-1");
        var replay = await fixture.CheckoutAsync(SubscriptionPlan.SixMonths, "key-1");

        Assert.True(first.IsSuccess);
        Assert.Equal(first.Value!.SessionId, replay.Value!.SessionId);
        Assert.Equal(1, fixture.Provider.CustomersCreated);
        Assert.Equal(1, fixture.Provider.CheckoutsCreated);
        Assert.Equal(fixture.TenantId, fixture.Subscription!.BillingTenantId);
    }

    [Fact]
    public async Task New_checkout_request_expires_previous_open_session()
    {
        var fixture = new Fixture();
        var first = await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");
        var second = await fixture.CheckoutAsync(SubscriptionPlan.OneYear, "key-2");

        Assert.NotEqual(first.Value!.SessionId, second.Value!.SessionId);
        Assert.Equal([first.Value.SessionId], fixture.Provider.Expired);
        Assert.Equal(SubscriptionPlan.OneYear, fixture.Subscription!.CheckoutPlan);
    }

    [Fact]
    public async Task Active_recurring_subscription_blocks_second_checkout()
    {
        var fixture = new Fixture();
        fixture.Subscription = new SubscriptionEntity(fixture.UserId, fixture.TenantId);
        fixture.Subscription.SetBillingCustomer(fixture.TenantId, "cus_test_1");
        fixture.Subscription.SynchronizeRecurring("sub_test_1", SubscriptionPlan.OneMonth, "active", false, null);

        var result = await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");

        Assert.Equal(SubscriptionErrors.ExistingRecurringSubscription, result.Error);
        Assert.Equal(0, fixture.Provider.CheckoutsCreated);
    }

    [Fact]
    public async Task Active_legacy_access_blocks_checkout_so_users_are_not_charged_for_unused_time()
    {
        var fixture = new Fixture();
        fixture.Subscription = new SubscriptionEntity(fixture.UserId, fixture.TenantId);
        fixture.Subscription.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, DateTime.UtcNow);

        var result = await fixture.CheckoutAsync(SubscriptionPlan.OneYear, "key-1");

        Assert.Equal(SubscriptionErrors.ExistingRecurringSubscription, result.Error);
        Assert.Equal(0, fixture.Provider.CustomersCreated);
    }

    [Fact]
    public async Task Unconfigured_or_nonmember_checkout_does_not_call_stripe()
    {
        var unconfigured = new Fixture();
        unconfigured.Provider.IsConfigured = false;
        var nonmember = new Fixture { IsMember = false };

        Assert.Equal(SubscriptionErrors.CheckoutNotConfigured,
            (await unconfigured.CheckoutAsync(SubscriptionPlan.OneMonth, "key")).Error);
        Assert.False((await nonmember.CheckoutAsync(SubscriptionPlan.OneMonth, "key")).IsSuccess);
        Assert.Equal(0, unconfigured.Provider.CustomersCreated + nonmember.Provider.CustomersCreated);
    }

    [Fact]
    public async Task Confirm_rejects_checkout_from_another_customer()
    {
        var fixture = new Fixture();
        await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");
        fixture.Provider.Checkouts["cs_test_foreign"] =
            new("cs_test_foreign", "cus_test_other", "sub_test_other", "complete", null, DateTimeOffset.UtcNow);

        var result = await fixture.Service.ConfirmCheckoutAsync(fixture.UserId, fixture.TenantId,
            new() { SessionId = "cs_test_foreign" }, default);

        Assert.Equal(SubscriptionErrors.CheckoutNotFound, result.Error);
        Assert.Null(fixture.Subscription!.StripeSubscriptionId);
    }

    [Theory]
    [InlineData(300, true)]
    [InlineData(1, false)]
    public async Task Confirm_extends_access_only_when_full_plan_price_was_paid(int amountPaid, bool extends)
    {
        var fixture = new Fixture();
        var checkout = await fixture.CheckoutAsync(SubscriptionPlan.SixMonths, "key-1");
        var paidThrough = DateTime.UtcNow.AddMonths(6);
        fixture.Provider.Complete(checkout.Value!.SessionId, "sub_test_1",
            new("sub_test_1", "cus_test_1", SubscriptionPlan.SixMonths, "active", false, "in_test_1",
                paidThrough, amountPaid, "usd", RecurringAmount: 300m));

        var result = await fixture.Service.ConfirmCheckoutAsync(fixture.UserId, fixture.TenantId,
            new() { SessionId = checkout.Value.SessionId }, default);

        Assert.True(result.IsSuccess);
        Assert.Equal("sub_test_1", fixture.Subscription!.StripeSubscriptionId);
        Assert.Equal("active", fixture.Subscription.BillingStatus);
        Assert.Equal(extends, fixture.Subscription.ExpiresAt == paidThrough);
    }

    [Fact]
    public async Task Duplicate_webhook_event_is_processed_once()
    {
        var fixture = new Fixture();
        await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");
        fixture.Provider.Subscriptions["sub_test_1"] = new("sub_test_1", "cus_test_1", SubscriptionPlan.OneMonth,
            "active", false, "in_test_1", DateTime.UtcNow.AddMonths(1), 50m, "usd", RecurringAmount: 50m);
        fixture.Provider.Event = new("evt_test_1", "cus_test_1", "sub_test_1");

        Assert.True((await fixture.Service.ProcessWebhookAsync("{}", "sig", default)).IsSuccess);
        Assert.True((await fixture.Service.ProcessWebhookAsync("{}", "sig", default)).IsSuccess);

        Assert.Equal(1, fixture.Provider.SubscriptionReads);
        Assert.Equal(["evt_test_1"], fixture.Receipts);
        Assert.True(fixture.Subscription!.IsActive);
    }

    [Fact]
    public async Task Late_event_for_old_subscription_does_not_overwrite_live_subscription()
    {
        var fixture = new Fixture();
        await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");
        fixture.Subscription!.SynchronizeRecurring("sub_test_new", SubscriptionPlan.OneMonth, "active", false, null);
        fixture.Provider.Event = new("evt_test_old", "cus_test_1", "sub_test_old");

        Assert.True((await fixture.Service.ProcessWebhookAsync("{}", "sig", default)).IsSuccess);

        Assert.Equal(0, fixture.Provider.SubscriptionReads);
        Assert.Equal("sub_test_new", fixture.Subscription.StripeSubscriptionId);
        Assert.Equal("active", fixture.Subscription.BillingStatus);
    }

    [Fact]
    public async Task Coupon_checkout_charges_a_lower_first_period_and_reserves_one_use()
    {
        var fixture = new Fixture();
        var coupon = fixture.Catalog.AddCoupon("WELCOME", 20);

        var result = await fixture.CheckoutAsync(SubscriptionPlan.SixMonths, "key-1", "welcome");

        Assert.True(result.IsSuccess);
        var request = Assert.Single(fixture.Provider.Requests);
        Assert.Equal(300m, request.RecurringAmount);
        Assert.Equal(240m, request.FirstPeriodAmount);
        var redemption = Assert.Single(fixture.Catalog.Redemptions);
        Assert.Equal(coupon.Id, redemption.PromotionId);
        Assert.Equal(redemption.Id, request.RedemptionId);
        Assert.Equal(result.Value!.SessionId, redemption.CheckoutSessionId);
        Assert.Equal(BillingRedemptionStatus.Pending, redemption.Status);
        Assert.Contains(coupon.Id, fixture.Catalog.Locks);
    }

    [Fact]
    public async Task Rejected_coupon_stops_checkout_before_stripe()
    {
        var fixture = new Fixture();
        fixture.Catalog.AddCoupon("SIX", 20, BillingPromotionPlans.SixMonths);

        var result = await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1", "SIX");

        Assert.Equal(BillingCatalogErrors.CouponRejected, result.Error);
        Assert.Equal(0, fixture.Provider.CheckoutsCreated);
        Assert.Empty(fixture.Catalog.Redemptions);
    }

    [Fact]
    public async Task Replacing_a_checkout_releases_its_reservation()
    {
        var fixture = new Fixture();
        fixture.Catalog.AddCoupon("WELCOME", 20);
        await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1", "WELCOME");

        await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-2");

        Assert.Equal(BillingRedemptionStatus.Released, Assert.Single(fixture.Catalog.Redemptions).Status);
        Assert.Equal(50m, fixture.Provider.Requests[^1].FirstPeriodAmount);
    }

    [Fact]
    public async Task Card_payments_turned_off_stop_new_card_checkouts_before_stripe()
    {
        var fixture = new Fixture();
        fixture.Catalog.Settings.CardPaymentsEnabled = false;

        Assert.Equal(SubscriptionTierErrors.CardPaymentsDisabled,
            (await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1")).Error);
        Assert.Empty(fixture.Provider.Requests);
        Assert.False((await fixture.Service.GetConfigurationAsync(fixture.TenantId, default)).IsConfigured);

        fixture.Catalog.Settings.CardPaymentsEnabled = true;
        Assert.True((await fixture.Service.GetConfigurationAsync(fixture.TenantId, default)).IsConfigured);
        Assert.True((await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-2")).IsSuccess);
    }

    [Fact]
    public async Task Disabled_plan_cannot_be_bought()
    {
        var fixture = new Fixture();
        fixture.Catalog.Settings.OneYearEnabled = false;

        Assert.Equal(BillingCatalogErrors.PlanUnavailable,
            (await fixture.CheckoutAsync(SubscriptionPlan.OneYear, "key-1")).Error);
    }

    [Fact]
    public async Task Trial_is_requested_for_new_accounts_and_its_zero_invoice_grants_access_once()
    {
        var fixture = new Fixture();
        fixture.Catalog.Settings.TrialEnabled = true;
        var checkout = await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");
        Assert.Equal(7, Assert.Single(fixture.Provider.Requests).TrialDays);
        var trialEnd = DateTime.UtcNow.AddDays(7);
        fixture.Provider.Complete(checkout.Value!.SessionId, "sub_test_1",
            new("sub_test_1", "cus_test_1", SubscriptionPlan.OneMonth, "trialing", false, "in_test_0",
                trialEnd, 0m, "usd", 50m, null, 7));

        await fixture.Service.ConfirmCheckoutAsync(fixture.UserId, fixture.TenantId,
            new() { SessionId = checkout.Value.SessionId }, default);

        Assert.Equal(trialEnd, fixture.Subscription!.ExpiresAt);
        Assert.NotNull(fixture.Subscription.TrialUsedAt);
        Assert.False(new BillingPriceResolver(fixture.Catalog, TimeProvider.System)
            .IsTrialEligible(fixture.Catalog.Settings, fixture.Subscription));
    }

    [Fact]
    public async Task Paid_discounted_first_period_grants_access_and_finalizes_the_redemption()
    {
        var fixture = new Fixture();
        fixture.Catalog.AddCampaign(10);
        var checkout = await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1");
        var redemption = Assert.Single(fixture.Catalog.Redemptions);
        var paidThrough = DateTime.UtcNow.AddMonths(1);
        fixture.Provider.Complete(checkout.Value!.SessionId, "sub_test_1",
            new("sub_test_1", "cus_test_1", SubscriptionPlan.OneMonth, "active", false, "in_test_1",
                paidThrough, 45m, "usd", 50m, 45m, 0, redemption.Id));

        await fixture.Service.ConfirmCheckoutAsync(fixture.UserId, fixture.TenantId,
            new() { SessionId = checkout.Value.SessionId }, default);

        Assert.Equal(paidThrough, fixture.Subscription!.ExpiresAt);
        Assert.Equal(BillingRedemptionStatus.Redeemed, redemption.Status);
        Assert.Null(fixture.Subscription.TrialUsedAt);
    }

    [Fact]
    public void Stripe_provider_verifies_signed_test_events_and_rejects_bad_signatures()
    {
        const string secret = "whsec_unit_test_secret";
        var provider = new StripeBillingProvider(Microsoft.Extensions.Options.Options.Create(new StripeBillingOptions
        {
            SecretKey = "sk_test_unit",
            WebhookSecret = secret,
            AppBaseUrl = "http://localhost:3000"
        }), NullLogger<StripeBillingProvider>.Instance);
        const string payload = """
            {"id":"evt_test_1","object":"event","api_version":"2025-01-27.acacia","created":1700000000,
             "livemode":false,"type":"customer.subscription.updated","data":{"object":{"id":"sub_test_1",
             "object":"subscription","customer":"cus_test_1","livemode":false}}}
            """;
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}")));

        var valid = provider.VerifyWebhook(payload, $"t={timestamp},v1={signature}");
        var invalid = provider.VerifyWebhook(payload, $"t={timestamp},v1={new string('0', 64)}");

        Assert.True(valid.IsSuccess);
        Assert.Equal(new ProviderBillingEvent("evt_test_1", "cus_test_1", "sub_test_1"), valid.Value);
        Assert.Equal(SubscriptionErrors.InvalidWebhook, invalid.Error);
    }

    [Theory]
    [InlineData("sk_live_x", "whsec_x", "http://localhost:3000", false)]
    [InlineData("sk_test_x", "whsec_x", "http://example.com", false)]
    [InlineData("sk_test_x", "whsec_x", "https://app.example.com/billing", false)]
    [InlineData("rk_test_x", "whsec_x", "https://app.example.com", true)]
    [InlineData("rkcs_test_x", "whsec_x", "http://localhost:3000", true)]
    [InlineData("rk_live_x", "whsec_x", "http://localhost:3000", false)]
    [InlineData("sk_test_x", "whsec_x", "http://localhost:3000", true)]
    public void Options_accept_only_test_keys_and_safe_origins(string key, string webhook, string url, bool expected) =>
        Assert.Equal(expected, new StripeBillingOptions
        {
            SecretKey = key,
            WebhookSecret = webhook,
            AppBaseUrl = url
        }.IsConfigured);

    [Fact]
    public async Task Checkout_sells_the_chosen_tier_at_its_price_and_passes_the_tax_setting()
    {
        var fixture = new Fixture();
        fixture.Catalog.Settings.StripeTaxEnabled = true;

        var result = await fixture.CheckoutAsync(SubscriptionPlan.OneMonth, "key-1", tier: SubscriptionTier.Ultra);

        Assert.True(result.IsSuccess);
        var request = Assert.Single(fixture.Provider.Requests);
        Assert.Equal(SubscriptionTier.Ultra, request.Tier);
        Assert.Equal(200m, request.RecurringAmount);
        Assert.True(request.AutomaticTax);
        Assert.Equal(SubscriptionTier.Ultra, fixture.Subscription!.CheckoutTier);
    }

    [Fact]
    public async Task Card_upgrade_applies_now_and_charges_the_prorated_difference()
    {
        var fixture = new Fixture();
        fixture.Subscribe(SubscriptionTier.Pro);
        fixture.Provider.PreviewAmount = 32.88m;

        var preview = await fixture.Changes.PreviewAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Max }, default);
        var result = await fixture.Changes.ChangeAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Max }, "change-1", default);

        Assert.Equal(SubscriptionChangeKind.Upgrade, preview.Value!.Kind);
        Assert.Equal(32.88m, preview.Value.AmountDueNow);
        Assert.Equal(SubscriptionChangeService.StripeMethod, preview.Value.Method);
        Assert.True(result.IsSuccess);
        Assert.Equal(SubscriptionTier.Max, result.Value!.Tier);
        var change = Assert.Single(fixture.Provider.Changes);
        Assert.True(change.Immediate);
        Assert.Equal(100m, change.RecurringAmount);
        Assert.Equal(SubscriptionTier.Max, fixture.Subscription!.TierAt(DateTime.UtcNow));
    }

    [Fact]
    public async Task Card_downgrade_keeps_the_current_tier_until_the_period_ends()
    {
        var fixture = new Fixture();
        fixture.Subscribe(SubscriptionTier.Ultra);
        var periodEnd = fixture.Subscription!.ExpiresAt;

        var preview = await fixture.Changes.PreviewAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Pro }, default);
        var result = await fixture.Changes.ChangeAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Pro }, "change-1", default);

        Assert.Equal(SubscriptionChangeKind.Downgrade, preview.Value!.Kind);
        Assert.Equal(0m, preview.Value.AmountDueNow);
        Assert.Equal(periodEnd, preview.Value.EffectiveAt);
        Assert.Equal(SubscriptionTier.Ultra, result.Value!.Tier);
        Assert.Equal(SubscriptionTier.Pro, result.Value.ScheduledTier);
        Assert.False(Assert.Single(fixture.Provider.Changes).Immediate);
        Assert.Equal(SubscriptionTier.Ultra, fixture.Subscription.TierAt(periodEnd.AddSeconds(-1)));
        Assert.Equal(periodEnd, fixture.Subscription.ScheduledTierAt);
    }

    [Fact]
    public async Task Declined_upgrade_changes_nothing_and_a_lower_tier_cannot_shorten_the_period()
    {
        var fixture = new Fixture();
        fixture.Subscribe(SubscriptionTier.Max, SubscriptionPlan.OneYear);
        fixture.Provider.DeclineChange = true;

        var declined = await fixture.Changes.ChangeAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Ultra }, "change-1", default);
        var shorter = await fixture.Changes.PreviewAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Pro, Plan = SubscriptionPlan.OneMonth }, default);
        var same = await fixture.Changes.PreviewAsync(fixture.UserId, fixture.TenantId,
            new() { Tier = SubscriptionTier.Max }, default);

        Assert.Equal(SubscriptionTierErrors.ChangePaymentFailed, declined.Error);
        Assert.Equal(SubscriptionTier.Max, fixture.Subscription!.TierAt(DateTime.UtcNow));
        Assert.Equal(SubscriptionTierErrors.PeriodChangeNotSupported, shorter.Error);
        Assert.Equal(SubscriptionTierErrors.NoChange, same.Error);
    }

    [Fact]
    public async Task Synchronization_reads_the_tier_and_accepts_the_paid_upgrade_invoice()
    {
        var paidThrough = DateTime.UtcNow.AddDays(10);
        var remote = new ProviderSubscription("sub_1", "cus_1", SubscriptionPlan.OneMonth, "active", false, "in_2",
            paidThrough, 21.37m, "usd", 200m, Tier: SubscriptionTier.Ultra, LatestInvoiceReason: "subscription_update");

        Assert.True(RecurringBillingService.IsEntitled(remote));
        Assert.False(RecurringBillingService.IsEntitled(remote with { LatestInvoiceReason = "subscription_cycle" }));
    }

    private sealed class Fixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid TenantId { get; } = Guid.NewGuid();
        public bool IsMember { get; init; } = true;
        public SubscriptionEntity? Subscription { get; set; }
        public List<string> Receipts { get; } = [];
        public FakeProvider Provider { get; } = new();
        public RecurringBillingService Service { get; }

        public Fixture()
        {
            Service = new(
                Stub<IUserRepository>((_, _) => Task.FromResult<UserEntity?>(new() { Id = UserId })),
                Stub<ISubscriptionRepository>(HandleSubscriptionRepository),
                Stub<IUnitOfWork>((method, _) => method.Name == nameof(IUnitOfWork.BeginTransactionAsync)
                    ? Task.FromResult(Stub<IUnitOfWorkTransaction>((m, _) =>
                        m.Name == nameof(IAsyncDisposable.DisposeAsync) ? ValueTask.CompletedTask : Task.CompletedTask))
                    : Task.FromResult(1)),
                Stub<ITenantMembershipService>((_, _) => Task.FromResult(IsMember)),
                Stub<ISubscriptionService>((_, _) => Task.FromResult(
                    Result<SubscriptionResponse>.Success(new SubscriptionResponse { UserId = UserId }))),
                Provider,
                new BillingPriceResolver(Catalog, TimeProvider.System),
                Catalog,
                TimeProvider.System);
        }

        public FakeBillingCatalog Catalog { get; } = new();

        public SubscriptionChangeService Changes => new(
            Stub<ISubscriptionRepository>(HandleSubscriptionRepository), Provider,
            new BillingPriceResolver(Catalog, TimeProvider.System),
            Stub<ITenantMembershipService>((_, _) => Task.FromResult(IsMember)),
            Stub<IUnitOfWork>((method, _) => method.Name == nameof(IUnitOfWork.BeginTransactionAsync)
                ? Task.FromResult(Stub<IUnitOfWorkTransaction>((m, _) =>
                    m.Name == nameof(IAsyncDisposable.DisposeAsync) ? ValueTask.CompletedTask : Task.CompletedTask))
                : Task.FromResult(1)),
            TimeProvider.System);

        public Task<Result<BillingCheckoutResponse>> CheckoutAsync(SubscriptionPlan plan, string key,
            string? coupon = null, SubscriptionTier? tier = null) =>
            Service.CreateCheckoutAsync(UserId, TenantId, new() { Plan = plan, CouponCode = coupon, Tier = tier }, key,
                default);

        /// <summary>A paying card subscriber of <paramref name="tier"/>, paid for 20 more days.</summary>
        public void Subscribe(SubscriptionTier tier, SubscriptionPlan plan = SubscriptionPlan.OneMonth)
        {
            var paidThrough = DateTime.UtcNow.AddDays(20);
            var amount = Catalog.Settings.PriceOf(tier, plan);
            Subscription = new SubscriptionEntity(UserId, TenantId);
            Subscription.SetBillingCustomer(TenantId, "cus_test_1");
            Subscription.SynchronizeRecurring("sub_test_1", plan, "active", false, paidThrough, tier);
            Provider.Subscriptions["sub_test_1"] = new("sub_test_1", "cus_test_1", plan, "active", false, "in_1",
                paidThrough, amount, "usd", amount, Tier: tier);
        }

        private object? HandleSubscriptionRepository(MethodInfo method, object?[]? args) => method.Name switch
        {
            nameof(ISubscriptionRepository.GetAsync) => Task.FromResult(Subscription),
            nameof(ISubscriptionRepository.GetByStripeCustomerIdAsync) => Task.FromResult(
                Subscription?.StripeCustomerId == (string)args![0]! ? Subscription : null),
            nameof(ISubscriptionRepository.LockBillingUserAsync) => Task.CompletedTask,
            nameof(ISubscriptionRepository.HasWebhookReceiptAsync) => Task.FromResult(Receipts.Contains((string)args![0]!)),
            nameof(ISubscriptionRepository.AddWebhookReceiptAsync) => AddReceipt((StripeWebhookReceiptEntity)args![0]!),
            nameof(ISubscriptionRepository.AddAsync) => AddSubscription((SubscriptionEntity)args![0]!),
            nameof(ISubscriptionRepository.Update) => null,
            _ => throw new NotSupportedException(method.Name)
        };

        private Task AddReceipt(StripeWebhookReceiptEntity receipt) { Receipts.Add(receipt.EventId); return Task.CompletedTask; }
        private Task AddSubscription(SubscriptionEntity entity) { Subscription = entity; return Task.CompletedTask; }
    }

    private sealed class FakeProvider : IStripeBillingProvider
    {
        public bool IsConfigured { get; set; } = true;
        public int CustomersCreated { get; private set; }
        public int CheckoutsCreated { get; private set; }
        public int SubscriptionReads { get; private set; }
        public List<ProviderCheckoutRequest> Requests { get; } = [];
        public List<string> Expired { get; } = [];
        public Dictionary<string, ProviderCheckout> Checkouts { get; } = [];
        public Dictionary<string, ProviderSubscription> Subscriptions { get; } = [];
        public ProviderBillingEvent? Event { get; set; }

        public BillingCheckoutConfigResponse Configuration => new("Stripe", true, IsConfigured);

        public Task<string> CreateCustomerAsync(Guid userId, CancellationToken cancellationToken)
        {
            CustomersCreated++;
            return Task.FromResult("cus_test_1");
        }

        public Task<ProviderCheckout> CreateCheckoutAsync(ProviderCheckoutRequest request,
            CancellationToken cancellationToken)
        {
            CheckoutsCreated++;
            Requests.Add(request);
            var id = $"cs_test_{CheckoutsCreated}";
            Checkouts[id] = new(id, request.CustomerId, null, "open", $"https://checkout.stripe.test/{id}",
                DateTimeOffset.UtcNow.AddHours(1));
            return Task.FromResult(Checkouts[id]);
        }

        public Task<ProviderCheckout> GetCheckoutAsync(string sessionId, CancellationToken cancellationToken) =>
            Task.FromResult(Checkouts[sessionId]);

        public Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken)
        {
            Expired.Add(sessionId);
            Checkouts[sessionId] = Checkouts[sessionId] with { Status = "expired" };
            return Task.CompletedTask;
        }

        public Task<ProviderSubscription> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
        {
            SubscriptionReads++;
            return Task.FromResult(Subscriptions[subscriptionId]);
        }

        public Task<BillingPortalResponse> CreatePortalAsync(string customerId, CancellationToken cancellationToken) =>
            Task.FromResult(new BillingPortalResponse("https://billing.stripe.test/portal"));

        public List<ProviderSubscriptionChange> Changes { get; } = [];
        public decimal PreviewAmount { get; set; }
        public bool DeclineChange { get; set; }

        public Task<decimal> PreviewChangeAsync(ProviderSubscriptionChange change, CancellationToken cancellationToken) =>
            Task.FromResult(change.Immediate ? PreviewAmount : 0m);

        public Task ChangeSubscriptionAsync(ProviderSubscriptionChange change, CancellationToken cancellationToken)
        {
            if (DeclineChange)
                throw new BillingProviderException("declined", paymentDeclined: true);
            Changes.Add(change);
            var current = Subscriptions[change.SubscriptionId];
            Subscriptions[change.SubscriptionId] = change.Immediate
                ? current with
                {
                    Plan = change.Plan,
                    Tier = change.Tier,
                    RecurringAmount = change.RecurringAmount,
                    AmountPaid = PreviewAmount,
                    LatestInvoiceReason = "subscription_update",
                    PreviousTier = null,
                    TierChangeAt = null
                }
                : current with
                {
                    Tier = change.Tier,
                    RecurringAmount = change.RecurringAmount,
                    PreviousTier = change.PreviousTier,
                    TierChangeAt = current.PaidThrough
                };
            return Task.CompletedTask;
        }

        public Result<ProviderBillingEvent?> VerifyWebhook(string payload, string signature) =>
            Result<ProviderBillingEvent?>.Success(Event);

        public void Complete(string sessionId, string subscriptionId, ProviderSubscription subscription)
        {
            Checkouts[sessionId] = Checkouts[sessionId] with { Status = "complete", SubscriptionId = subscriptionId };
            Subscriptions[subscriptionId] = subscription;
        }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Handler>();
        ((Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    public class Handler : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> InvokeHandler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeHandler(method!, args);
    }
}
