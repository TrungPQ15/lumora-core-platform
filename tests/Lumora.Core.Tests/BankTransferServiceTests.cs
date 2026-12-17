using System.Reflection;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Options;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class BankTransferServiceTests
{
    private const string ApiKey = "sepay-unit-test-key-0123456789";

    [Fact]
    public async Task Start_charges_the_quoted_price_in_vnd_rounded_up_with_a_unique_code_and_qr()
    {
        var fixture = new Fixture();
        fixture.Catalog.Settings.VndPerUsd = 25_432.5m;

        var result = await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1");

        Assert.True(result.IsSuccess);
        var transfer = result.Value!;
        Assert.Equal(1_272_000m, transfer.Amount); // 50 × 25,432.5 = 1,271,625 → next 1,000
        Assert.Equal("VND", transfer.Currency);
        Assert.Matches(new Regex("^LMR[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{8}$"), transfer.PaymentCode);
        Assert.Contains("acc=0123456789", transfer.QrImageUrl);
        Assert.Contains("amount=1272000", transfer.QrImageUrl);
        Assert.Contains($"des={transfer.PaymentCode}", transfer.QrImageUrl);
        Assert.Equal(PaymentStatus.Pending, transfer.Status);
        Assert.Equal(PaymentMethod.BankTransfer, Assert.Single(fixture.Payments).Method);
    }

    [Fact]
    public async Task Start_is_unavailable_when_switched_off_or_not_configured()
    {
        var off = new Fixture();
        off.Catalog.Settings.BankTransferEnabled = false;
        var unconfigured = new Fixture(new BankTransferOptions());

        Assert.Equal(BankTransferErrors.Unavailable, (await off.StartAsync(SubscriptionPlan.OneMonth, "k")).Error);
        Assert.Equal(BankTransferErrors.Unavailable, (await unconfigured.StartAsync(SubscriptionPlan.OneMonth, "k")).Error);
        Assert.False((await off.Service.GetConfigAsync(off.TenantId, default)).Available);
        Assert.Empty(off.Payments);
    }

    [Fact]
    public async Task Repeated_key_returns_the_same_transfer_and_a_new_one_replaces_the_pending_one()
    {
        var fixture = new Fixture();
        var first = await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1");
        var replay = await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1");
        var second = await fixture.StartAsync(SubscriptionPlan.OneYear, "key-2");

        Assert.Equal(first.Value!.PaymentId, replay.Value!.PaymentId);
        Assert.NotEqual(first.Value.PaymentCode, second.Value!.PaymentCode);
        Assert.Equal(PaymentStatus.Failed, fixture.Payments.Single(payment => payment.Id == first.Value.PaymentId).Status);
        Assert.Equal(PaymentStatus.Pending, fixture.Payments.Single(payment => payment.Id == second.Value.PaymentId).Status);
    }

    [Fact]
    public async Task Live_stripe_subscription_blocks_a_transfer()
    {
        var fixture = new Fixture { Subscription = new SubscriptionEntity(Guid.Empty, Guid.Empty) };
        fixture.Subscription.SetBillingCustomer(fixture.TenantId, "cus_test_1");
        fixture.Subscription.SynchronizeRecurring("sub_test_1", SubscriptionPlan.OneMonth, "active", false, null);

        var result = await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1");

        Assert.Equal(SubscriptionErrors.ExistingRecurringSubscription, result.Error);
    }

    [Fact]
    public async Task Webhook_rejects_a_wrong_key_and_records_nothing()
    {
        var fixture = new Fixture();
        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;

        var result = await fixture.Service.ProcessWebhookAsync("Apikey wrong-key", Paid(1, transfer), null, default);

        Assert.Equal(BankTransferErrors.InvalidWebhookKey, result.Error);
        Assert.Empty(fixture.Receipts);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(fixture.Payments).Status);
    }

    private const string SigningSecret = "whsec_sepay-unit-test-secret-0123456789";

    private static BankTransferOptions SignedOptions(string apiKey = "") => new()
    {
        BankName = "Vietcombank",
        AccountNumber = "0123456789",
        AccountHolder = "LUMORA TEST",
        WebhookApiKey = apiKey,
        WebhookSigningSecret = SigningSecret
    };

    // As SePay signs a delivery: sha256=<hex of HMAC-SHA256("{timestamp}.{raw body}", secret)>.
    private static SePayWebhookDelivery Signed(SePayTransaction transaction, DateTimeOffset at,
        string secret = SigningSecret)
    {
        var body = System.Text.Json.JsonSerializer.Serialize(transaction);
        var timestamp = at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var mac = System.Security.Cryptography.HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret),
            System.Text.Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
        return new(null, "sha256=" + Convert.ToHexStringLower(mac), timestamp, body);
    }

    [Fact]
    public async Task A_signed_delivery_activates_the_plan_with_only_the_signing_secret_configured()
    {
        var fixture = new Fixture(SignedOptions());
        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;

        var result = await fixture.Service.ProcessWebhookAsync(Signed(Paid(7, transfer), DateTimeOffset.UtcNow), null, default);

        Assert.True(result.IsSuccess, result.Error?.Message);
        Assert.Equal(BankTransferReceiptOutcome.Matched, result.Value!.Outcome);
        Assert.Equal(PaymentStatus.Succeeded, Assert.Single(fixture.Payments).Status);
    }

    [Fact]
    public async Task A_delivery_with_a_bad_signature_a_changed_body_or_an_old_timestamp_is_refused()
    {
        var fixture = new Fixture(SignedOptions());
        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;
        var now = DateTimeOffset.UtcNow;
        var good = Signed(Paid(8, transfer), now);

        SePayWebhookDelivery[] refused =
        [
            Signed(Paid(8, transfer), now, "whsec_another-secret-0123456789"),
            good with { Body = good.Body.Replace("\"transferAmount\":", "\"transferAmount\":1") },
            Signed(Paid(8, transfer), now - BankTransferService.SignatureMaxAge - TimeSpan.FromMinutes(1)),
            good with { Signature = null },
            good with { Timestamp = "not-a-time" },
            // Without an API key configured, an Authorization header alone is not enough.
            new($"Apikey {ApiKey}", null, null, good.Body)
        ];
        foreach (var delivery in refused)
            Assert.Equal(BankTransferErrors.InvalidWebhookKey,
                (await fixture.Service.ProcessWebhookAsync(delivery, null, default)).Error);

        Assert.Empty(fixture.Receipts);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(fixture.Payments).Status);
    }

    [Fact]
    public async Task A_raw_delivery_with_the_api_key_still_works_and_a_malformed_body_is_rejected()
    {
        var fixture = new Fixture(SignedOptions(ApiKey));
        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;
        var body = System.Text.Json.JsonSerializer.Serialize(Paid(9, transfer));

        var paid = await fixture.Service.ProcessWebhookAsync(new($"Apikey {ApiKey}", null, null, body), null, default);
        var malformed = await fixture.Service.ProcessWebhookAsync(new($"Apikey {ApiKey}", null, null, "{not json"), null, default);

        Assert.Equal(BankTransferReceiptOutcome.Matched, paid.Value!.Outcome);
        Assert.Equal(BankTransferErrors.InvalidWebhookPayload, malformed.Error);
    }

    [Fact]
    public void Bank_transfer_needs_a_webhook_key_or_a_signing_secret_of_16_characters()
    {
        Assert.True(SignedOptions().IsConfigured);
        Assert.False(new BankTransferOptions
        {
            BankName = "Vietcombank",
            AccountNumber = "0123456789",
            AccountHolder = "LUMORA TEST",
            WebhookSigningSecret = "short"
        }.IsConfigured);
    }

    [Fact]
    public async Task Paid_transfer_activates_the_plan_once_even_when_the_webhook_repeats()
    {
        var fixture = new Fixture();
        var transfer = (await fixture.StartAsync(SubscriptionPlan.SixMonths, "key-1")).Value!;

        var first = await fixture.WebhookAsync(Paid(92704, transfer));
        var expiresAfterFirst = fixture.Subscription!.ExpiresAt;
        var repeat = await fixture.WebhookAsync(Paid(92704, transfer));

        Assert.Equal(BankTransferReceiptOutcome.Matched, first.Value!.Outcome);
        Assert.True(repeat.Value!.Duplicate);
        Assert.Equal(expiresAfterFirst, fixture.Subscription.ExpiresAt);
        Assert.InRange((fixture.Subscription.ExpiresAt - DateTime.UtcNow.AddMonths(6)).Duration(), TimeSpan.Zero,
            TimeSpan.FromMinutes(1));
        var payment = Assert.Single(fixture.Payments);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal("92704", payment.ProviderTransactionId);
        Assert.Single(fixture.Receipts);
    }

    [Fact]
    public async Task Money_for_a_replaced_transfer_still_activates_the_plan_it_was_sent_for()
    {
        var fixture = new Fixture();
        // The payer scans the first QR and pays, then starts a new transfer before the bank feed arrives.
        var paid = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;
        var newer = (await fixture.StartAsync(SubscriptionPlan.OneYear, "key-2")).Value!;
        Assert.Equal(PaymentStatus.Failed, fixture.Payments.Single(payment => payment.Id == paid.PaymentId).Status);

        var result = await fixture.WebhookAsync(Paid(5001, paid));
        var underpaid = await fixture.WebhookAsync(Paid(5002, newer) with { TransferAmount = 1_000m });

        Assert.Equal(BankTransferReceiptOutcome.Matched, result.Value!.Outcome);
        var payment = fixture.Payments.Single(value => value.Id == paid.PaymentId);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal("5001", payment.ProviderTransactionId);
        Assert.Null(payment.FailureReason);
        Assert.InRange((fixture.Subscription!.ExpiresAt - DateTime.UtcNow.AddMonths(1)).Duration(), TimeSpan.Zero,
            TimeSpan.FromMinutes(1));
        Assert.Equal(BankTransferReceiptOutcome.Underpaid, underpaid.Value!.Outcome);
    }

    [Fact]
    public async Task Code_is_found_in_the_memo_when_the_provider_did_not_extract_it()
    {
        var fixture = new Fixture();
        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;
        var memo = Paid(7, transfer) with { Code = null, Content = $"NGUYEN VAN A chuyen tien {transfer.PaymentCode.ToLowerInvariant()} FT123" };

        var result = await fixture.WebhookAsync(memo);

        Assert.Equal(BankTransferReceiptOutcome.Matched, result.Value!.Outcome);
        Assert.Equal(transfer.PaymentCode, Assert.Single(fixture.Receipts).PaymentCode);
    }

    [Fact]
    public async Task Underpaid_unknown_and_outgoing_transactions_are_recorded_without_granting_access()
    {
        var fixture = new Fixture();
        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;

        var underpaid = await fixture.WebhookAsync(Paid(1, transfer) with { TransferAmount = transfer.Amount - 1_000m });
        var unknown = await fixture.WebhookAsync(Paid(2, transfer) with { Code = "LMRZZZZZZZZ", Content = "LMRZZZZZZZZ" });
        var outgoing = await fixture.WebhookAsync(Paid(3, transfer) with { TransferType = "out" });

        Assert.Equal(BankTransferReceiptOutcome.Underpaid, underpaid.Value!.Outcome);
        Assert.Equal(BankTransferReceiptOutcome.Unmatched, unknown.Value!.Outcome);
        Assert.Equal(BankTransferReceiptOutcome.Ignored, outgoing.Value!.Outcome);
        Assert.Equal(PaymentStatus.Pending, Assert.Single(fixture.Payments).Status);
        Assert.Null(fixture.Subscription);
        Assert.Equal(3, fixture.Receipts.Count);
    }

    [Fact]
    public async Task Campaign_price_is_charged_and_its_reservation_is_redeemed_when_paid()
    {
        var fixture = new Fixture();
        fixture.Catalog.AddCampaign(20);

        var transfer = (await fixture.StartAsync(SubscriptionPlan.OneMonth, "key-1")).Value!;
        var redemption = Assert.Single(fixture.Catalog.Redemptions);
        await fixture.WebhookAsync(Paid(11, transfer));

        Assert.Equal(BillingPricingRules.ToVnd(40m, BillingPricingRules.DefaultVndPerUsd), transfer.Amount);
        Assert.Equal(BillingRedemptionStatus.Redeemed, redemption.Status);
    }

    [Theory]
    [InlineData(1.0, 26_000, 26_000)]
    [InlineData(4.5, 26_000, 117_000)]
    [InlineData(19.99, 25_000, 500_000)]
    [InlineData(50.01, 26_000, 1_301_000)]
    public void Vnd_amounts_round_up_to_whole_thousands(double usd, double rate, double expected) =>
        Assert.Equal((decimal)expected, BillingPricingRules.ToVnd((decimal)usd, (decimal)rate));

    [Fact]
    public void Webhook_key_must_match_exactly() =>
        Assert.Multiple(
            () => Assert.True(BankTransferService.IsAuthorized($"Apikey {ApiKey}", ApiKey)),
            () => Assert.False(BankTransferService.IsAuthorized($"Bearer {ApiKey}", ApiKey)),
            () => Assert.False(BankTransferService.IsAuthorized($"Apikey {ApiKey}x", ApiKey)),
            () => Assert.False(BankTransferService.IsAuthorized(null, ApiKey)));

    private static SePayTransaction Paid(long id, BankTransferResponse transfer) => new()
    {
        Id = id,
        Gateway = "Vietcombank",
        TransactionDate = "2026-11-16 21:08:33",
        AccountNumber = "0123456789",
        Code = transfer.PaymentCode,
        Content = $"{transfer.PaymentCode} chuyen tien",
        TransferType = "in",
        TransferAmount = transfer.Amount,
        ReferenceCode = $"FT{id}"
    };

    [Fact]
    public async Task Transfer_for_a_tier_adds_vat_when_enabled()
    {
        var fixture = new Fixture();
        fixture.Catalog.Settings.TransferVatEnabled = true;
        fixture.Catalog.Settings.TransferVatPercent = 10m;

        var result = await fixture.StartRequestAsync(new() { Plan = SubscriptionPlan.SixMonths, Tier = SubscriptionTier.Max },
            "key-1");

        // Max $100 × 6 = $600, + 10% VAT = $660, × 26,000 VND.
        Assert.Equal(17_160_000m, result.Value!.Amount);
        Assert.Equal(SubscriptionTier.Max, result.Value.Tier);
        Assert.Equal(10m, result.Value.VatPercent);
    }

    [Fact]
    public async Task Upgrade_transfer_charges_the_difference_for_the_days_left_and_keeps_the_end_date()
    {
        var fixture = new Fixture { Subscription = new SubscriptionEntity(Guid.Empty, Guid.Empty) };
        fixture.Subscription.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, DateTime.UtcNow.AddMonths(-1).AddDays(15),
            SubscriptionTier.Pro, PaymentMethod.BankTransfer);
        var endsAt = fixture.Subscription.ExpiresAt;
        var expectedUsd = BillingPricingRules.UpgradeCharge(50m, 100m, DateTime.UtcNow, endsAt);

        var transfer = (await fixture.StartRequestAsync(new() { Tier = SubscriptionTier.Max, Upgrade = true }, "key-1")).Value!;
        var paid = await fixture.WebhookAsync(Paid(5, transfer));

        Assert.True(transfer.IsUpgrade);
        Assert.InRange(expectedUsd, 20m, 28m);
        Assert.Equal(BillingPricingRules.ToVnd(expectedUsd, BillingPricingRules.DefaultVndPerUsd), transfer.Amount);
        Assert.Equal(BankTransferReceiptOutcome.Matched, paid.Value!.Outcome);
        Assert.Equal(SubscriptionTier.Max, fixture.Subscription.TierAt(DateTime.UtcNow));
        Assert.Equal(endsAt, fixture.Subscription.ExpiresAt);
    }

    [Fact]
    public async Task Upgrade_transfer_needs_a_higher_tier_and_renewing_another_tier_starts_after_the_current_period()
    {
        var fixture = new Fixture { Subscription = new SubscriptionEntity(Guid.Empty, Guid.Empty) };
        fixture.Subscription.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, DateTime.UtcNow, SubscriptionTier.Max,
            PaymentMethod.BankTransfer);
        var endsAt = fixture.Subscription.ExpiresAt;

        var lower = await fixture.StartRequestAsync(new() { Tier = SubscriptionTier.Pro, Upgrade = true }, "key-1");
        var renewal = (await fixture.StartRequestAsync(new() { Plan = SubscriptionPlan.OneMonth, Tier = SubscriptionTier.Pro },
            "key-2")).Value!;
        await fixture.WebhookAsync(Paid(6, renewal));

        Assert.Equal(SubscriptionTierErrors.ChangeNeedsTransfer, lower.Error);
        Assert.Equal(SubscriptionTier.Max, fixture.Subscription.TierAt(DateTime.UtcNow));
        Assert.Equal(SubscriptionTier.Pro, fixture.Subscription.TierAt(endsAt.AddMinutes(1)));
        Assert.Equal(endsAt.AddMonths(1), fixture.Subscription.ExpiresAt);
    }

    private sealed class Fixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid TenantId { get; } = Guid.NewGuid();
        public SubscriptionEntity? Subscription { get; set; }
        public List<PaymentEntity> Payments { get; } = [];
        public List<BankTransferReceiptEntity> Receipts { get; } = [];
        public FakeBillingCatalog Catalog { get; } = new();
        public BankTransferService Service { get; }

        public Fixture(BankTransferOptions? options = null)
        {
            Catalog.Settings.BankTransferEnabled = true;
            Service = new(
                Microsoft.Extensions.Options.Options.Create(options ?? new BankTransferOptions
                {
                    BankName = "Vietcombank",
                    AccountNumber = "0123456789",
                    AccountHolder = "LUMORA TEST",
                    WebhookApiKey = ApiKey
                }),
                Stub<IUserRepository>((_, _) => Task.FromResult<UserEntity?>(new() { Id = UserId })),
                Stub<ISubscriptionRepository>(HandleSubscriptions),
                Stub<IPaymentRepository>(HandlePayments),
                Stub<IPaymentAuditLogRepository>((_, _) => Task.CompletedTask),
                Stub<IBankTransferRepository>(HandleTransfers),
                new BillingPriceResolver(Catalog, TimeProvider.System),
                Catalog,
                Stub<ITenantMembershipService>((_, _) => Task.FromResult(true)),
                Stub<IUnitOfWork>((method, _) => method.Name == nameof(IUnitOfWork.BeginTransactionAsync)
                    ? Task.FromResult(Stub<IUnitOfWorkTransaction>((m, _) =>
                        m.Name == nameof(IAsyncDisposable.DisposeAsync) ? ValueTask.CompletedTask : Task.CompletedTask))
                    : Task.FromResult(1)),
                TimeProvider.System);
        }

        public Task<Lumora.Core.Application.Common.Result<BankTransferResponse>> StartAsync(SubscriptionPlan plan,
            string key) =>
            Service.StartAsync(UserId, TenantId, new() { Plan = plan }, key, null, default);

        public Task<Lumora.Core.Application.Common.Result<BankTransferResponse>> StartRequestAsync(
            StartBankTransferRequest request, string key) =>
            Service.StartAsync(UserId, TenantId, request, key, null, default);

        public Task<Lumora.Core.Application.Common.Result<BankTransferWebhookResult>> WebhookAsync(
            SePayTransaction transaction) =>
            Service.ProcessWebhookAsync($"Apikey {ApiKey}", transaction, null, default);

        private object? HandleSubscriptions(MethodInfo method, object?[]? args) => method.Name switch
        {
            nameof(ISubscriptionRepository.GetAsync) => Task.FromResult(Subscription),
            nameof(ISubscriptionRepository.LockBillingUserAsync) => Task.CompletedTask,
            nameof(ISubscriptionRepository.AddAsync) => Set((SubscriptionEntity)args![0]!),
            nameof(ISubscriptionRepository.Update) => null,
            _ => throw new NotSupportedException(method.Name)
        };

        private object? HandlePayments(MethodInfo method, object?[]? args) => method.Name switch
        {
            nameof(IPaymentRepository.GetByIdempotencyKeyAsync) => Task.FromResult(
                Payments.SingleOrDefault(payment => payment.IdempotencyKey == (string)args![2]!)),
            nameof(IPaymentRepository.GetByIdForUserAsync) => Task.FromResult(
                Payments.SingleOrDefault(payment => payment.Id == (Guid)args![0]!)),
            nameof(IPaymentRepository.AddAsync) => Add(Payments, (PaymentEntity)args![0]!),
            nameof(IPaymentRepository.Update) => null,
            _ => throw new NotSupportedException(method.Name)
        };

        private object? HandleTransfers(MethodInfo method, object?[]? args) => method.Name switch
        {
            nameof(IBankTransferRepository.PaymentCodeExistsAsync) => Task.FromResult(
                Payments.Any(payment => payment.PaymentCode == (string)args![0]!)),
            nameof(IBankTransferRepository.GetByPaymentCodeAsync) => Task.FromResult(
                Payments.SingleOrDefault(payment => payment.PaymentCode == (string)args![0]!)),
            nameof(IBankTransferRepository.ListPendingTransfersAsync) => Task.FromResult<IReadOnlyList<PaymentEntity>>(
                Payments.Where(payment => payment.Method == PaymentMethod.BankTransfer &&
                    payment.Status == PaymentStatus.Pending).ToList()),
            nameof(IBankTransferRepository.ReceiptExistsAsync) => Task.FromResult(
                Receipts.Any(receipt => receipt.ProviderTransactionId == (string)args![1]!)),
            nameof(IBankTransferRepository.AddReceiptAsync) => Add(Receipts, (BankTransferReceiptEntity)args![0]!),
            _ => throw new NotSupportedException(method.Name)
        };

        private Task Set(SubscriptionEntity subscription) { Subscription = subscription; return Task.CompletedTask; }
        private static Task Add<T>(List<T> list, T item) { list.Add(item); return Task.CompletedTask; }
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
