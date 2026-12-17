using Lumora.Core.Application.Features.Billing.Constants;
using Lumora.Core.Application.Features.Billing.Notifications;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Models;
using Lumora.Core.Application.Features.Billing.Options;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Application.Features.Billing.Services;

/// <summary>
/// A transfer pays one period of a plan in VND. Its amount and memo code are fixed when it is created; the
/// bank-feed webhook matches the code, checks the amount and activates or extends access exactly once.
/// See docs/billing-bank-transfer-plan.md.
/// </summary>
public sealed class BankTransferService(
    IOptions<BankTransferOptions> options,
    IUserRepository userRepository,
    ISubscriptionRepository subscriptionRepository,
    IPaymentRepository paymentRepository,
    IPaymentAuditLogRepository auditLogRepository,
    IBankTransferRepository transfers,
    IBillingPriceResolver priceResolver,
    IBillingCatalogRepository catalog,
    ITenantMembershipService membership,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    IBillingNotifier? notifier = null) : IBankTransferService
{
    public const string Currency = "VND";
    public const string Provider = "SePay";
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int CodeSuffixLength = 8;
    private const int MaxContentLength = 500;

    private BankTransferOptions Options => options.Value;

    public async Task<BankTransferConfigResponse> GetConfigAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
        var available = Options.IsConfigured && settings.BankTransferEnabled;
        return new(available, available ? Options.BankName : null);
    }

    public async Task<Result<BankTransferResponse>> StartAsync(Guid userId, Guid tenantId,
        StartBankTransferRequest request, string? idempotencyKey, string? correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = idempotencyKey?.Trim();
        if (string.IsNullOrWhiteSpace(key))
            return Result<BankTransferResponse>.Failure(SubscriptionErrors.IdempotencyKeyRequired);
        if (key.Length > PaymentLimits.MaxIdempotencyKeyLength)
            return Result<BankTransferResponse>.Failure(SubscriptionErrors.IdempotencyKeyTooLong);
        var tier = request.Tier ?? SubscriptionTier.Pro;
        if (!BillingPricingRules.IsPaid(tier))
            return Result<BankTransferResponse>.Failure(SubscriptionTierErrors.InvalidTier);
        var plan = request.Plan ?? SubscriptionPlan.OneMonth;
        if (!request.Upgrade && (request.Plan is null || !SubscriptionPlans.IsSupported(plan)))
            return Result<BankTransferResponse>.Failure(SubscriptionErrors.InvalidPlan);
        if (tenantId == Guid.Empty || !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<BankTransferResponse>.Failure(TenantErrors.MembershipRequired);
        if (await userRepository.GetByIdAsync(userId, cancellationToken) is null)
            return Result<BankTransferResponse>.Failure(SubscriptionErrors.UserNotFound);

        var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
        if (!Options.IsConfigured || !settings.BankTransferEnabled)
            return Result<BankTransferResponse>.Failure(BankTransferErrors.Unavailable);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await subscriptionRepository.LockBillingUserAsync(userId, cancellationToken);

        var existing = await paymentRepository.GetByIdempotencyKeyAsync(userId, tenantId, key, cancellationToken);
        if (existing is not null)
        {
            return existing.Method == PaymentMethod.BankTransfer && existing.Tier == tier &&
                existing.IsUpgrade == request.Upgrade && (request.Upgrade || existing.Plan == request.Plan)
                ? Result<BankTransferResponse>.Success(ToResponse(existing, VatOf(settings)))
                : Result<BankTransferResponse>.Failure(SubscriptionErrors.IdempotencyKeyReused);
        }

        var subscription = await subscriptionRepository.GetAsync(userId, tenantId, cancellationToken);
        if (subscription is not null && RecurringBillingService.HasBlockingSubscription(subscription))
            return Result<BankTransferResponse>.Failure(SubscriptionErrors.ExistingRecurringSubscription);
        var now = timeProvider.GetUtcNow();
        if (request.Upgrade)
        {
            var planned = SubscriptionChangeService.Plan(subscription, settings,
                new ChangeSubscriptionRequest { Tier = tier }, now.UtcDateTime);
            if (!planned.IsSuccess)
                return Result<BankTransferResponse>.Failure(planned.Error!);
            if (planned.Value!.Kind != SubscriptionChangeKind.Upgrade)
                return Result<BankTransferResponse>.Failure(SubscriptionTierErrors.ChangeNeedsTransfer);
            plan = subscription!.Plan;
        }

        // A new transfer replaces any earlier pending one, and its promotion reservation with it.
        foreach (var pending in await transfers.ListPendingTransfersAsync(userId, cancellationToken))
        {
            pending.MarkFailed(BankTransferAuditMessages.ReplacedByNewTransfer);
            paymentRepository.Update(pending);
            await AuditAsync(pending, PaymentAuditAction.Failed, PaymentStatus.Pending, pending.FailureReason,
                correlationId, cancellationToken);
        }
        await catalog.ReleasePendingAsync(userId, cancellationToken);

        var expiresAt = now.AddMinutes(Options.ExpiryMinutes);
        var code = await NewPaymentCodeAsync(cancellationToken);
        decimal amount;
        BillingPriceQuote? quote = null;
        if (request.Upgrade)
        {
            // An upgrade pays the price difference for the days left; promotions do not apply to it.
            amount = SubscriptionChangeService.TransferVnd(settings,
                SubscriptionChangeService.TransferUpgradeAmount(settings, subscription!, tier, now.UtcDateTime));
        }
        else
        {
            quote = await QuoteLockedAsync(settings, tier, plan, request.CouponCode, userId, cancellationToken);
            if (quote is null)
                return Result<BankTransferResponse>.Failure(BillingCatalogErrors.PlanUnavailable);
            if (!string.IsNullOrWhiteSpace(request.CouponCode) &&
                quote.CouponStatus is not (BillingCouponStatus.Applied or BillingCouponStatus.CampaignBetter))
                return Result<BankTransferResponse>.Failure(BillingCatalogErrors.CouponRejected);
            amount = SubscriptionChangeService.TransferVnd(settings, quote.FirstPeriodAmount);
        }

        BillingPromotionRedemptionEntity? redemption = null;
        if (quote?.IsDiscounted == true)
        {
            redemption = new BillingPromotionRedemptionEntity
            {
                PromotionId = quote.Promotion!.Id,
                UserId = userId,
                TenantId = tenantId,
                CheckoutSessionId = code,
                Plan = plan,
                RegularAmount = quote.RegularAmount,
                DiscountedAmount = quote.FirstPeriodAmount,
                CreatedAt = now,
                ExpiresAt = expiresAt
            };
            await catalog.AddRedemptionAsync(redemption, cancellationToken);
        }

        var payment = PaymentEntity.ForBankTransfer(userId, tenantId, plan, amount, Currency, key,
            PaymentRequestHasher.Compute(plan, amount, Currency), code, expiresAt.UtcDateTime, redemption?.Id, tier,
            request.Upgrade);
        await paymentRepository.AddAsync(payment, cancellationToken);
        await AuditAsync(payment, PaymentAuditAction.Created, null,
            request.Upgrade ? $"Bank transfer created for an upgrade to {tier}." : $"Bank transfer created for {tier}.",
            correlationId, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result<BankTransferResponse>.Success(ToResponse(payment, VatOf(settings)));
    }

    public async Task<Result<BankTransferResponse>> GetAsync(Guid userId, Guid paymentId,
        CancellationToken cancellationToken)
    {
        var payment = await paymentRepository.GetByIdForUserAsync(paymentId, userId, cancellationToken);
        return payment is { Method: PaymentMethod.BankTransfer }
            ? Result<BankTransferResponse>.Success(ToResponse(payment,
                VatOf(await priceResolver.GetSettingsAsync(payment.TenantId, cancellationToken))))
            : Result<BankTransferResponse>.Failure(SubscriptionErrors.PaymentNotFound);
    }

    public async Task<Result<BankTransferResponse>> CancelAsync(Guid userId, Guid paymentId, string? correlationId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await subscriptionRepository.LockBillingUserAsync(userId, cancellationToken);
        var payment = await paymentRepository.GetByIdForUserAsync(paymentId, userId, cancellationToken);
        if (payment is not { Method: PaymentMethod.BankTransfer })
            return Result<BankTransferResponse>.Failure(SubscriptionErrors.PaymentNotFound);
        if (payment.Status != PaymentStatus.Pending)
            return Result<BankTransferResponse>.Failure(BankTransferErrors.NotCancellable);

        payment.MarkFailed(BankTransferAuditMessages.CancelledByPayer);
        paymentRepository.Update(payment);
        await catalog.ReleasePendingAsync(userId, cancellationToken);
        await AuditAsync(payment, PaymentAuditAction.Failed, PaymentStatus.Pending, payment.FailureReason,
            correlationId, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Result<BankTransferResponse>.Success(ToResponse(payment,
            VatOf(await priceResolver.GetSettingsAsync(payment.TenantId, cancellationToken))));
    }

    public Task<Result<BankTransferWebhookResult>> ProcessWebhookAsync(string? authorization,
        SePayTransaction? transaction, string? correlationId, CancellationToken cancellationToken) =>
        !Options.IsConfigured || !IsAuthorized(authorization, Options.WebhookApiKey)
            ? Task.FromResult(Result<BankTransferWebhookResult>.Failure(BankTransferErrors.InvalidWebhookKey))
            : RecordAsync(transaction, correlationId, cancellationToken);

    public Task<Result<BankTransferWebhookResult>> ProcessWebhookAsync(SePayWebhookDelivery delivery,
        string? correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (!Options.IsConfigured || !IsAuthentic(delivery, Options, timeProvider.GetUtcNow()))
            return Task.FromResult(Result<BankTransferWebhookResult>.Failure(BankTransferErrors.InvalidWebhookKey));

        SePayTransaction? transaction;
        try
        {
            transaction = JsonSerializer.Deserialize<SePayTransaction>(delivery.Body, WebhookJson);
        }
        catch (JsonException)
        {
            return Task.FromResult(Result<BankTransferWebhookResult>.Failure(BankTransferErrors.InvalidWebhookPayload));
        }

        return RecordAsync(transaction, correlationId, cancellationToken);
    }

    private async Task<Result<BankTransferWebhookResult>> RecordAsync(SePayTransaction? transaction,
        string? correlationId, CancellationToken cancellationToken)
    {
        if (transaction is null || transaction.Id <= 0 || transaction.TransferAmount <= 0 ||
            string.IsNullOrWhiteSpace(transaction.TransferType))
            return Result<BankTransferWebhookResult>.Failure(BankTransferErrors.InvalidWebhookPayload);

        var transactionId = transaction.Id.ToString(global::System.Globalization.CultureInfo.InvariantCulture);
        if (await transfers.ReceiptExistsAsync(Provider, transactionId, cancellationToken))
            return Result<BankTransferWebhookResult>.Success(new(BankTransferReceiptOutcome.Matched, true));

        var receipt = new BankTransferReceiptEntity
        {
            Provider = Provider,
            ProviderTransactionId = transactionId,
            Gateway = Truncate(transaction.Gateway, 100),
            AccountNumber = Truncate(transaction.AccountNumber, 50),
            TransferType = Truncate(transaction.TransferType, 10),
            Amount = transaction.TransferAmount,
            Content = Truncate(transaction.Content, MaxContentLength),
            ReferenceCode = NullIfEmpty(Truncate(transaction.ReferenceCode, 100)),
            TransactionDate = NullIfEmpty(Truncate(transaction.TransactionDate, 30)),
            PaymentCode = FindPaymentCode(transaction, Options.CodePrefix),
            ReceivedAt = timeProvider.GetUtcNow()
        };

        var incoming = string.Equals(transaction.TransferType, "in", StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(receipt.AccountNumber, Options.AccountNumber, StringComparison.Ordinal) ||
             string.Equals(transaction.SubAccount, Options.AccountNumber, StringComparison.Ordinal));
        if (!incoming || receipt.PaymentCode is null)
            return await SaveUnmatchedAsync(receipt, incoming ? BankTransferReceiptOutcome.Unmatched
                : BankTransferReceiptOutcome.Ignored, cancellationToken);

        var payment = await transfers.GetByPaymentCodeAsync(receipt.PaymentCode, cancellationToken);
        if (payment is null)
            return await SaveUnmatchedAsync(receipt, BankTransferReceiptOutcome.Unmatched, cancellationToken);

        // The user's billing lock serializes concurrent deliveries of the same transaction with checkout changes.
        await using var dbTransaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await subscriptionRepository.LockBillingUserAsync(payment.UserId, cancellationToken);
        if (await transfers.ReceiptExistsAsync(Provider, transactionId, cancellationToken))
            return Result<BankTransferWebhookResult>.Success(new(BankTransferReceiptOutcome.Matched, true));

        receipt.PaymentId = payment.Id;
        // A payment closed before its money arrived (replaced by a newer transfer, cancelled or expired) is still
        // paid by a full transfer to its code: the payer sent the money for it, often while the page was open.
        var statusBefore = payment.Status;
        receipt.Outcome = payment.Status switch
        {
            PaymentStatus.Succeeded => BankTransferReceiptOutcome.AlreadyPaid,
            _ when receipt.Amount < payment.Amount => BankTransferReceiptOutcome.Underpaid,
            _ => BankTransferReceiptOutcome.Matched
        };

        SubscriptionEntity? applied = null;
        var before = SubscriptionSnapshot.None;
        if (receipt.Outcome == BankTransferReceiptOutcome.Matched)
        {
            // Access is granted in the tenant where the transfer was started (older payments: the default tenant).
            var tenantId = payment.TenantId ?? await membership.GetDefaultActiveTenantIdAsync(payment.UserId, cancellationToken)
                ?? throw new InvalidOperationException("A bank transfer without a tenant cannot be applied.");
            var subscription = await subscriptionRepository.GetAsync(payment.UserId, tenantId, cancellationToken);
            if (subscription is null)
            {
                subscription = new SubscriptionEntity(payment.UserId, tenantId);
                await subscriptionRepository.AddAsync(subscription, cancellationToken);
            }
            else
            {
                subscriptionRepository.Update(subscription);
            }

            var now = timeProvider.GetUtcNow();
            before = SubscriptionSnapshot.Of(subscription, now.UtcDateTime);
            applied = subscription;
            if (payment.IsUpgrade)
                subscription.UpgradeTierNow(payment.Tier, now.UtcDateTime);
            else
                subscription.ActivateOrExtend(payment.Plan, SubscriptionPlans.GetDurationInMonths(payment.Plan),
                    now.UtcDateTime, payment.Tier, PaymentMethod.BankTransfer);
            if (statusBefore == PaymentStatus.Failed)
                payment.MarkPaidByLateTransfer(transactionId);
            else
                payment.MarkPaidByTransfer(transactionId);
            paymentRepository.Update(payment);
            if (payment.PromotionRedemptionId is Guid redemptionId)
                await catalog.MarkRedeemedAsync(redemptionId, now, cancellationToken);
            await AuditAsync(payment, PaymentAuditAction.Succeeded, statusBefore,
                statusBefore == PaymentStatus.Failed
                    ? $"Bank transfer {transactionId} received after the payment was closed; access activated."
                    : $"Bank transfer {transactionId} received; access activated.", correlationId, cancellationToken);
        }
        else if (receipt.Outcome == BankTransferReceiptOutcome.Underpaid)
        {
            await AuditAsync(payment, PaymentAuditAction.Failed, payment.Status,
                $"Bank transfer {transactionId} paid {receipt.Amount:0} of {payment.Amount:0} {Currency}; left pending for support.",
                correlationId, cancellationToken);
        }

        await transfers.AddReceiptAsync(receipt, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);
        if (applied is not null && notifier is not null)
            await notifier.SubscriptionChangedAsync(before, applied, BillingChangeSource.Payment, cancellationToken);
        return Result<BankTransferWebhookResult>.Success(new(receipt.Outcome, false));
    }

    /// <summary>The configured prefix followed by eight code characters, from SePay's code or the memo.</summary>
    public static string? FindPaymentCode(SePayTransaction transaction, string prefix)
    {
        foreach (var candidate in new[] { transaction.Code, transaction.Content })
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            var match = Regex.Match(candidate, $"{Regex.Escape(prefix)}[A-Z0-9]{{{CodeSuffixLength}}}",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            if (match.Success)
                return match.Value.ToUpperInvariant();
        }

        return null;
    }

    /// <summary>
    /// A delivery is authentic when it carries a valid HMAC-SHA256 signature for the configured signing secret or
    /// the configured API key; either may be set, so switching SePay from one to the other needs no downtime.
    /// </summary>
    public static bool IsAuthentic(SePayWebhookDelivery delivery, BankTransferOptions options, DateTimeOffset now) =>
        IsSigned(delivery.Signature, delivery.Timestamp, delivery.Body, options.WebhookSigningSecret, now) ||
        IsAuthorized(delivery.Authorization, options.WebhookApiKey);

    /// <summary>
    /// Checks SePay's signature: <c>X-SePay-Signature: sha256=&lt;hex&gt;</c>, the HMAC-SHA256 of
    /// <c>{X-SePay-Timestamp}.{raw body}</c> with the secret, compared in constant time. The timestamp (Unix seconds)
    /// must be within <see cref="SignatureMaxAge"/> of now; a replay inside that window changes nothing, because each
    /// transaction is recorded once.
    /// </summary>
    public static bool IsSigned(string? signature, string? timestamp, string body, string secret, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signature) ||
            !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            Math.Abs(now.ToUnixTimeSeconds() - seconds) > SignatureMaxAge.TotalSeconds)
            return false;
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret.Trim()),
            Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
        var expected = Encoding.ASCII.GetBytes("sha256=" + Convert.ToHexStringLower(mac));
        var actual = Encoding.ASCII.GetBytes(signature.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>How far a signed delivery's timestamp may be from now (SePay retries for about 33 minutes).</summary>
    public static readonly TimeSpan SignatureMaxAge = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions WebhookJson = new(JsonSerializerDefaults.Web);

    /// <summary>Compares <c>Apikey &lt;key&gt;</c> in constant time.</summary>
    public static bool IsAuthorized(string? authorization, string apiKey)
    {
        if (string.IsNullOrWhiteSpace(authorization) || string.IsNullOrWhiteSpace(apiKey))
            return false;
        var expected = Encoding.UTF8.GetBytes($"Apikey {apiKey.Trim()}");
        var actual = Encoding.UTF8.GetBytes(authorization.Trim());
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static string QrImageUrl(BankTransferOptions options, decimal amount, string paymentCode) =>
        $"{options.QrImageBaseUrl.TrimEnd('/')}?acc={Uri.EscapeDataString(options.AccountNumber)}&bank={Uri.EscapeDataString(options.BankName)}" +
        $"&amount={decimal.ToInt64(amount)}&des={Uri.EscapeDataString(paymentCode)}" +
        $"&template={Uri.EscapeDataString(options.QrTemplate)}&holder={Uri.EscapeDataString(options.AccountHolder)}";

    private BankTransferResponse ToResponse(PaymentEntity payment, decimal? vatPercent) => new(
        payment.Id, payment.Plan, SubscriptionPlans.GetDurationInMonths(payment.Plan), payment.Amount, payment.Currency,
        payment.PaymentCode ?? string.Empty, Options.BankName, Options.AccountNumber, Options.AccountHolder,
        QrImageUrl(Options, payment.Amount, payment.PaymentCode ?? string.Empty), payment.Status, payment.CreatedAt,
        payment.ExpiresAt ?? payment.CreatedAt, payment.CompletedAt, payment.FailureReason, payment.Tier,
        payment.IsUpgrade, vatPercent);

    private static decimal? VatOf(BillingCatalogSettings settings) =>
        settings.TransferVatEnabled ? settings.TransferVatPercent : null;

    private async Task<Result<BankTransferWebhookResult>> SaveUnmatchedAsync(BankTransferReceiptEntity receipt,
        BankTransferReceiptOutcome outcome, CancellationToken cancellationToken)
    {
        receipt.Outcome = outcome;
        await transfers.AddReceiptAsync(receipt, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<BankTransferWebhookResult>.Success(new(outcome, false));
    }

    private async Task<string> NewPaymentCodeAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var code = Options.CodePrefix + RandomNumberGenerator.GetString(CodeAlphabet, CodeSuffixLength);
            if (!await transfers.PaymentCodeExistsAsync(code, cancellationToken))
                return code;
        }

        throw new InvalidOperationException("Could not generate a unique payment code.");
    }

    /// <summary>Quotes while holding the chosen promotion's lock, as card checkout does.</summary>
    private async Task<BillingPriceQuote?> QuoteLockedAsync(BillingCatalogSettings settings, SubscriptionTier tier,
        SubscriptionPlan plan, string? couponCode, Guid userId, CancellationToken cancellationToken)
    {
        var quote = await priceResolver.QuoteAsync(settings, plan, couponCode, userId, false, cancellationToken, tier);
        for (var attempt = 0; attempt < 3 && quote?.IsDiscounted == true; attempt++)
        {
            var promotionId = quote.Promotion!.Id;
            await catalog.LockPromotionAsync(promotionId, cancellationToken);
            quote = await priceResolver.QuoteAsync(settings, plan, couponCode, userId, false, cancellationToken, tier);
            if (quote?.Promotion?.Id == promotionId || quote?.IsDiscounted != true)
                return quote;
        }

        return quote;
    }

    private Task AuditAsync(PaymentEntity payment, PaymentAuditAction action, PaymentStatus? fromStatus,
        string? message, string? correlationId, CancellationToken cancellationToken) =>
        auditLogRepository.AddAsync(new PaymentAuditLogEntity(payment.Id, payment.UserId, payment.IdempotencyKey,
            action, fromStatus, payment.Status, message, correlationId, payment.TenantId), cancellationToken);

    private static string Truncate(string? value, int length)
    {
        var text = value?.Trim() ?? string.Empty;
        return text.Length <= length ? text : text[..length];
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
