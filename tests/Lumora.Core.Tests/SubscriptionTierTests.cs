using System.Reflection;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Application.Features.Billing.Validators;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>Tier prices, chat usage limits and manual grants (docs/billing-tiers-usage-limits-plan.md).</summary>
public sealed class SubscriptionTierTests
{
    [Fact]
    public void Default_tier_prices_apply_the_period_discounts()
    {
        var settings = new BillingSettingsEntity();

        Assert.Equal(45m, settings.PriceOf(SubscriptionTier.Pro, SubscriptionPlan.OneMonth));
        Assert.Equal(251.10m, settings.PriceOf(SubscriptionTier.Pro, SubscriptionPlan.SixMonths));
        Assert.Equal(459m, settings.PriceOf(SubscriptionTier.Pro, SubscriptionPlan.OneYear));
        Assert.Equal(558m, settings.PriceOf(SubscriptionTier.Max, SubscriptionPlan.SixMonths));
        Assert.Equal(1020m, settings.PriceOf(SubscriptionTier.Max, SubscriptionPlan.OneYear));
        Assert.Equal(1116m, settings.PriceOf(SubscriptionTier.Ultra, SubscriptionPlan.SixMonths));
        Assert.Equal(2040m, settings.PriceOf(SubscriptionTier.Ultra, SubscriptionPlan.OneYear));
        Assert.Equal(13.75m, settings.WeeklyBudgetOf(SubscriptionTier.Max));
        Assert.Equal(7.5m, settings.SessionBudgetOf(SubscriptionTier.Ultra));
        Assert.Equal(0.275m, settings.WeeklyBudgetOf(SubscriptionTier.Free)); // a tenth of Pro
        Assert.Equal(0.075m, settings.SessionBudgetOf(SubscriptionTier.Free));
    }

    [Fact]
    public void Every_tier_is_a_multiple_of_pro_set_by_the_admin()
    {
        var settings = new BillingSettingsEntity();
        settings.SetMultipliers(SubscriptionTier.Free, 0.2m, 0.25m);
        settings.SetMultipliers(SubscriptionTier.Ultra, 12m, 8m);

        Assert.Equal(0.15m, settings.SessionBudgetOf(SubscriptionTier.Free));
        Assert.Equal(0.6875m, settings.WeeklyBudgetOf(SubscriptionTier.Free));
        Assert.Equal(9m, settings.SessionBudgetOf(SubscriptionTier.Ultra));
        Assert.Equal(22m, settings.WeeklyBudgetOf(SubscriptionTier.Ultra));
        Assert.Equal(1m, settings.WeeklyMultiplierOf(SubscriptionTier.Pro));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetMultipliers(SubscriptionTier.Pro, 2m, 2m));
        Assert.Equal(
            [SubscriptionTier.Free, SubscriptionTier.Pro, SubscriptionTier.Max, SubscriptionTier.Ultra],
            BillingPricingService.Allowances(settings).Select(value => value.Tier));
    }

    [Fact]
    public void Settings_need_free_max_and_ultra_multipliers_and_keep_pro_at_one()
    {
        var validator = new UpdateBillingSettingsValidator();
        static BillingTierAllowance Allow(SubscriptionTier tier, decimal session, decimal weekly) =>
            new(tier, session, weekly);
        UpdateBillingSettingsRequest Request(params BillingTierAllowance[] allowances) => new(
            Enum.GetValues<SubscriptionPlan>().Select(plan => new BillingPlanSettingRequest(plan, null, true)).ToList(),
            false, 7, 1,
            Tiers: [new(SubscriptionTier.Pro, 45m, true), new(SubscriptionTier.Max, 100m, true),
                new(SubscriptionTier.Ultra, 200m, true)],
            Limits: new BillingUsageLimitsSettings(5, 0.75m, 2.75m, allowances),
            Tax: new BillingTaxSettings(false, false, 10m));

        var valid = Request(Allow(SubscriptionTier.Free, 0.1m, 0.1m), Allow(SubscriptionTier.Pro, 1m, 1m),
            Allow(SubscriptionTier.Max, 5m, 5m), Allow(SubscriptionTier.Ultra, 10m, 10m));
        var missingFree = Request(Allow(SubscriptionTier.Max, 5m, 5m), Allow(SubscriptionTier.Ultra, 10m, 10m));
        var proChanged = Request(Allow(SubscriptionTier.Free, 0.1m, 0.1m), Allow(SubscriptionTier.Pro, 2m, 1m),
            Allow(SubscriptionTier.Max, 5m, 5m), Allow(SubscriptionTier.Ultra, 10m, 10m));
        var tooSmall = Request(Allow(SubscriptionTier.Free, 0.001m, 0.1m), Allow(SubscriptionTier.Max, 5m, 5m),
            Allow(SubscriptionTier.Ultra, 10m, 10m));

        Assert.True(validator.Validate(valid).IsValid);
        Assert.False(validator.Validate(missingFree).IsValid);
        Assert.False(validator.Validate(proChanged).IsValid);
        Assert.False(validator.Validate(tooSmall).IsValid);
    }

    [Fact]
    public void Card_payments_are_on_by_default_and_a_tenant_copy_keeps_the_choice()
    {
        Assert.True(new BillingSettingsEntity().CardPaymentsEnabled);
        var tenant = new TenantBillingSettingsEntity();
        tenant.CopyValuesFrom(new BillingSettingsEntity { CardPaymentsEnabled = false, BankTransferEnabled = true });
        Assert.False(tenant.CardPaymentsEnabled);
        Assert.True(tenant.BankTransferEnabled);
    }

    [Fact]
    public void Margin_preview_compares_the_highest_model_cost_with_the_monthly_revenue()
    {
        var margins = BillingAdminService.Margins(new BillingSettingsEntity());

        Assert.Equal(9, margins.Count);
        var ultraYearly = margins.Single(value => value is { Tier: SubscriptionTier.Ultra, Plan: SubscriptionPlan.OneYear });
        Assert.Equal(170m, ultraYearly.RevenuePerMonth);
        Assert.Equal(119.17m, ultraYearly.MaxModelCostPerMonth); // 27.50 a week × 52 / 12
        Assert.True(margins.All(value => value.CostShare < 0.75m));
    }

    [Fact]
    public void Another_tier_bought_during_a_period_starts_when_that_period_ends()
    {
        var now = DateTime.UtcNow;
        var subscription = new SubscriptionEntity(Guid.NewGuid(), Guid.NewGuid());
        subscription.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, now, SubscriptionTier.Ultra);
        var firstEnd = subscription.ExpiresAt;

        subscription.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, now, SubscriptionTier.Pro);

        Assert.Equal(SubscriptionTier.Ultra, subscription.TierAt(now));
        Assert.Equal(SubscriptionTier.Pro, subscription.TierAt(firstEnd.AddSeconds(1)));
        Assert.Equal(SubscriptionTier.Free, subscription.TierAt(subscription.ExpiresAt));

        subscription.Grant(SubscriptionTier.Free, SubscriptionPlan.OneMonth, now, now);
        Assert.Equal(SubscriptionTier.Free, subscription.TierAt(now.AddSeconds(1)));
        Assert.Equal(PaymentMethod.Manual, subscription.AccessMethod);
    }

    [Fact]
    public void Upgrade_charge_is_the_monthly_difference_for_the_days_left_with_a_floor()
    {
        var now = new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal(27.12m, BillingPricingRules.UpgradeCharge(45m, 100m, now, now.AddDays(15)));
        Assert.Equal(BillingPricingRules.MinimumUpgradeCharge,
            BillingPricingRules.UpgradeCharge(45m, 100m, now, now.AddMinutes(5)));
        Assert.Equal(110m, BillingPricingRules.WithVat(100m, 10m));
    }

    [Fact]
    public void Weeks_repeat_every_seven_days_from_the_first_message()
    {
        var anchor = new DateTime(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc);
        Assert.Equal(anchor.AddDays(14), UsageLimitService.WeekStart(anchor, anchor.AddDays(20)));
    }

    [Fact]
    public async Task Free_has_the_same_session_and_week_windows_with_a_tenth_of_pros_allowance()
    {
        var fixture = new UsageFixture();

        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
        fixture.Spend(0.08m); // Free's session allowance is $0.075 (a tenth of Pro's $0.75)
        var refused = await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default);
        var usage = await fixture.Service.GetAsync(fixture.UserId, fixture.TenantId, default);
        fixture.Clock.Advance(TimeSpan.FromHours(5));
        var newSession = await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default);

        Assert.Equal(SubscriptionTier.Free, usage.Tier);
        Assert.Equal(SubscriptionTierErrors.UsageLimitReached, refused.Error);
        Assert.Equal(106.7m, usage.Session.UsedPercent);
        Assert.Equal(29.1m, usage.Weekly.UsedPercent); // $0.08 of $0.275
        Assert.Equal(usage.Session.ResetsAt, usage.AvailableAgainAt);
        Assert.True(newSession.IsSuccess);
    }

    [Fact]
    public async Task Upgrading_from_free_keeps_the_windows_and_measures_them_against_the_larger_allowance()
    {
        var fixture = new UsageFixture();
        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
        fixture.Spend(0.08m);
        Assert.False((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);

        fixture.Subscribe(SubscriptionTier.Pro);
        var usage = await fixture.Service.GetAsync(fixture.UserId, fixture.TenantId, default);

        Assert.Equal(10.7m, usage.Session.UsedPercent); // the same $0.08 of Pro's $0.75
        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
    }

    [Fact]
    public async Task Paid_tiers_stop_at_the_session_allowance_until_a_new_session_opens()
    {
        var fixture = new UsageFixture();
        fixture.Subscribe(SubscriptionTier.Pro);

        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
        fixture.Spend(0.80m); // Pro's session allowance is $0.75
        var refused = await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default);
        var usage = await fixture.Service.GetAsync(fixture.UserId, fixture.TenantId, default);
        fixture.Clock.Advance(TimeSpan.FromHours(5));
        var newSession = await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default);

        Assert.Equal(SubscriptionTierErrors.UsageLimitReached, refused.Error);
        Assert.Equal(106.7m, usage.Session.UsedPercent);
        Assert.Equal(29.1m, usage.Weekly.UsedPercent);
        Assert.Equal(usage.Session.ResetsAt, usage.AvailableAgainAt);
        Assert.True(newSession.IsSuccess);
    }

    [Fact]
    public async Task Max_gets_five_times_pro_and_the_week_limit_holds_across_sessions()
    {
        var fixture = new UsageFixture();
        fixture.Subscribe(SubscriptionTier.Max);
        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
        fixture.Spend(3m); // within Max's $3.75 session
        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);

        for (var session = 0; session < 3; session++)
        {
            fixture.Clock.Advance(TimeSpan.FromHours(6));
            Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
            fixture.Spend(3.6m);
        }
        fixture.Clock.Advance(TimeSpan.FromHours(6));

        // $13.80 spent this week, past Max's $13.75 weekly allowance.
        Assert.Equal(SubscriptionTierErrors.UsageLimitReached,
            (await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).Error);
        fixture.Clock.Advance(TimeSpan.FromDays(7));
        Assert.True((await fixture.Service.TryStartAsync(fixture.UserId, fixture.TenantId, default)).IsSuccess);
    }

    [Fact]
    public async Task Grant_needs_the_permission_and_a_reason()
    {
        var denied = new GrantFixture(Array.Empty<string>());
        var allowed = new GrantFixture([Permissions.Billing.GrantSubscription]);

        var noPermission = await denied.Service.GrantAsync(denied.Request(SubscriptionTier.Max), null, default);
        var noReason = await allowed.Service.GrantAsync(allowed.Request(SubscriptionTier.Max) with { Reason = " " },
            null, default);

        Assert.Equal(SubscriptionTierErrors.GrantAccessDenied, noPermission.Error);
        Assert.Equal("VALIDATION_ERROR", noReason.Error!.Code);
        Assert.Empty(allowed.Payments);
    }

    [Fact]
    public async Task Grant_sets_the_plan_and_records_a_manual_payment_and_audit()
    {
        var fixture = new GrantFixture([Permissions.Billing.GrantSubscription]);
        var until = DateTime.UtcNow.AddMonths(6);

        var result = await fixture.Service.GrantAsync(fixture.Request(SubscriptionTier.Ultra, until) with
        {
            AmountReceived = 1_000_000m,
            Currency = "vnd"
        }, "trace-1", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(SubscriptionTier.Ultra, result.Value!.Tier);
        Assert.Equal("Manual", result.Value.AccessMethod);
        var payment = Assert.Single(fixture.Payments);
        Assert.Equal(PaymentMethod.Manual, payment.Method);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal("VND", payment.Currency);
        Assert.Equal("Paid in cash at the office", payment.Note);
        Assert.Equal(fixture.AdminId, payment.RecordedByUserId);
        Assert.Equal(PaymentAuditAction.ManualGrant, Assert.Single(fixture.PaymentAudit).Action);
        Assert.Equal("SubscriptionGranted", Assert.Single(fixture.Audits));
    }

    [Fact]
    public async Task Grant_is_refused_while_a_card_subscription_is_live()
    {
        var fixture = new GrantFixture([Permissions.Billing.GrantSubscription]);
        fixture.Subscription = new SubscriptionEntity(fixture.UserId, fixture.TenantId);
        fixture.Subscription.SetBillingCustomer(Guid.NewGuid(), "cus_1");
        fixture.Subscription.SynchronizeRecurring("sub_1", SubscriptionPlan.OneMonth, "active", false,
            DateTime.UtcNow.AddDays(3));

        var result = await fixture.Service.GrantAsync(fixture.Request(SubscriptionTier.Max), null, default);

        Assert.Equal(SubscriptionTierErrors.GrantBlockedByStripe, result.Error);
        Assert.Empty(fixture.Payments);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>The usage service over in-memory windows and usage costs, with a clock the test moves.</summary>
    private sealed class UsageFixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid TenantId { get; } = Guid.NewGuid();
        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 11, 18, 3, 0, 0, TimeSpan.Zero));
        public FakeBillingCatalog Catalog { get; } = new();
        public BillingSettingsEntity Settings => Catalog.Settings;
        public SubscriptionEntity? Subscription { get; private set; }
        public UsageLimitService Service { get; }
        private readonly InMemoryWindows _windows = new();

        public UsageFixture()
        {
            Service = new UsageLimitService(new BillingPriceResolver(Catalog, Clock),
                Stub<ISubscriptionRepository>((method, _) => method.Name == nameof(ISubscriptionRepository.GetAsync)
                    ? Task.FromResult(Subscription)
                    : throw new NotSupportedException(method.Name)),
                _windows,
                Clock);
        }

        public void Subscribe(SubscriptionTier tier)
        {
            Subscription = new SubscriptionEntity(UserId, TenantId);
            Subscription.ActivateOrExtend(SubscriptionPlan.OneYear, 12, Clock.GetUtcNow().UtcDateTime, tier);
        }

        public void Spend(decimal usd) => _windows.Costs.Add((Clock.GetUtcNow().UtcDateTime, usd));
    }

    private sealed class InMemoryWindows : IUsageWindowRepository
    {
        public UsageWindowEntity? Window { get; private set; }
        public List<(DateTime At, decimal Usd)> Costs { get; } = [];

        public Task<UsageWindowEntity?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Window is null ? null : Copy(Window));

        public Task<UsageWindowEntity> OpenWindowsAsync(Guid userId, DateTime now, TimeSpan sessionLength,
            CancellationToken cancellationToken)
        {
            Window ??= new UsageWindowEntity { UserId = userId };
            if (Window.SessionStartedAt is null || Window.SessionStartedAt <= now - sessionLength)
                Window.SessionStartedAt = now;
            Window.WeeklyAnchorAt ??= now;
            return Task.FromResult(Copy(Window));
        }

        public Task<decimal> SumCostSinceAsync(Guid userId, DateTime since, CancellationToken cancellationToken) =>
            Task.FromResult(Costs.Where(cost => cost.At >= since).Sum(cost => cost.Usd));

        private static UsageWindowEntity Copy(UsageWindowEntity value) => new()
        {
            UserId = value.UserId,
            SessionStartedAt = value.SessionStartedAt,
            WeeklyAnchorAt = value.WeeklyAnchorAt
        };
    }

    private sealed class GrantFixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid TenantId { get; } = Guid.NewGuid();
        public Guid AdminId { get; } = Guid.NewGuid();
        public SubscriptionEntity? Subscription { get; set; }
        public List<PaymentEntity> Payments { get; } = [];
        public List<PaymentAuditLogEntity> PaymentAudit { get; } = [];
        public List<string> Audits { get; } = [];
        public SubscriptionGrantService Service { get; }

        public GrantFixture(IReadOnlyCollection<string> permissions)
        {
            var tenantId = TenantId;
            var user = new UserEntity { Id = UserId, Email = "rider@bike-rental.test" };
            Service = new SubscriptionGrantService(
                Stub<ISubscriptionRepository>(HandleSubscriptions),
                Stub<IPaymentRepository>((method, args) => method.Name == nameof(IPaymentRepository.AddAsync)
                    ? Add(Payments, (PaymentEntity)args![0]!)
                    : throw new NotSupportedException(method.Name)),
                Stub<IPaymentAuditLogRepository>((_, args) => Add(PaymentAudit, (PaymentAuditLogEntity)args![0]!)),
                Stub<IUserRepository>((_, _) => Task.FromResult<UserEntity?>(user)),
                Stub<ITenantMembershipService>((_, _) => Task.FromResult(true)),
                Stub<ICurrentUser>((method, _) => method.Name switch
                {
                    "get_UserId" => (Guid?)AdminId,
                    "get_TenantId" => (Guid?)tenantId,
                    "get_IsAuthenticated" => true,
                    "get_Permissions" => permissions,
                    _ => null
                }),
                Stub<IAdminActionAuditor>((method, args) => method.Name switch
                {
                    "get_CanAudit" => true,
                    _ => Record((string)args![0]!)
                }),
                Stub<IUnitOfWork>((method, _) => method.Name == nameof(IUnitOfWork.BeginTransactionAsync)
                    ? Task.FromResult(Stub<IUnitOfWorkTransaction>((m, _) =>
                        m.Name == nameof(IAsyncDisposable.DisposeAsync) ? ValueTask.CompletedTask : Task.CompletedTask))
                    : Task.FromResult(1)),
                new GrantSubscriptionValidator(TimeProvider.System),
                TimeProvider.System);
        }

        public GrantSubscriptionRequest Request(SubscriptionTier tier, DateTime? until = null) =>
            new(UserId, null, tier, SubscriptionPlan.SixMonths, until ?? DateTime.UtcNow.AddMonths(1), null, null,
                "Paid in cash at the office");

        private Task Record(string action) { Audits.Add(action); return Task.CompletedTask; }

        private object? HandleSubscriptions(MethodInfo method, object?[]? args) => method.Name switch
        {
            nameof(ISubscriptionRepository.GetAsync) => Task.FromResult(Subscription),
            nameof(ISubscriptionRepository.LockBillingUserAsync) => Task.CompletedTask,
            nameof(ISubscriptionRepository.AddAsync) => SetSubscription((SubscriptionEntity)args![0]!),
            nameof(ISubscriptionRepository.Update) => null,
            _ => throw new NotSupportedException(method.Name)
        };

        private Task SetSubscription(SubscriptionEntity value) { Subscription = value; return Task.CompletedTask; }
    }

    private static Task Add<T>(List<T> list, T value) { list.Add(value); return Task.CompletedTask; }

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
