using Lumora.Core.Application.Features.Billing.Notifications;
using System.Security.Cryptography;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Models;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

public sealed class RecurringBillingService(
    IUserRepository userRepository,
    ISubscriptionRepository subscriptionRepository,
    IUnitOfWork unitOfWork,
    ITenantMembershipService membership,
    ISubscriptionService subscriptionService,
    IStripeBillingProvider provider,
    IBillingPriceResolver priceResolver,
    IBillingCatalogRepository catalog,
    TimeProvider timeProvider,
    IBillingNotifier? notifier = null) : IRecurringBillingService
{
    private static readonly HashSet<string> BlockingStatuses =
        ["active", "trialing", "past_due", "unpaid", "incomplete", "paused"];

    public BillingCheckoutConfigResponse Configuration => provider.Configuration;

    public async Task<BillingCheckoutConfigResponse> GetConfigurationAsync(Guid? tenantId,
        CancellationToken cancellationToken)
    {
        var configuration = provider.Configuration;
        if (!configuration.IsConfigured) return configuration;
        var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
        return configuration with { IsConfigured = settings.CardPaymentsEnabled };
    }

    public async Task<Result<BillingCheckoutResponse>> CreateCheckoutAsync(Guid userId, Guid tenantId,
        StartUpgradeRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = idempotencyKey?.Trim();
        if (string.IsNullOrWhiteSpace(key))
            return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.IdempotencyKeyRequired);
        if (key.Length > PaymentLimits.MaxIdempotencyKeyLength)
            return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.IdempotencyKeyTooLong);
        if (!request.Plan.HasValue || !SubscriptionPlans.IsSupported(request.Plan.Value))
            return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.InvalidPlan);
        var tier = request.Tier ?? SubscriptionTier.Pro;
        if (!Domain.Features.Billing.BillingPricingRules.IsPaid(tier))
            return Result<BillingCheckoutResponse>.Failure(SubscriptionTierErrors.InvalidTier);

        var access = await ValidateAccessAsync(userId, tenantId, cancellationToken);
        if (access is not null)
            return Result<BillingCheckoutResponse>.Failure(access);
        // The workspace chooses how people pay (2026-12-06): no new card checkout while card payments are off.
        if (!(await priceResolver.GetSettingsAsync(tenantId, cancellationToken)).CardPaymentsEnabled)
            return Result<BillingCheckoutResponse>.Failure(SubscriptionTierErrors.CardPaymentsDisabled);

        var plan = request.Plan.Value;
        try
        {
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
            await subscriptionRepository.LockBillingUserAsync(userId, cancellationToken);
            var subscription = await GetOrCreateAsync(userId, tenantId, cancellationToken);

            if (subscription.IsActive || HasBlockingSubscription(subscription))
                return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.ExistingRecurringSubscription);

            if (subscription.StripeCustomerId is null)
                subscription.SetBillingCustomer(tenantId,
                    await provider.CreateCustomerAsync(userId, cancellationToken));

            var previousSessionId = subscription.CheckoutSessionId;
            if (previousSessionId is not null)
            {
                var previous = await provider.GetCheckoutAsync(previousSessionId, cancellationToken);
                if (previous.Status == "complete" && previous.SubscriptionId is not null)
                {
                    await SynchronizeAsync(subscription, previous.SubscriptionId, cancellationToken);
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.ExistingRecurringSubscription);
                }

                if (previous.Status == "open")
                {
                    if (subscription.CheckoutRequestKey == key && subscription.CheckoutPlan == plan &&
                        (subscription.CheckoutTier ?? SubscriptionTier.Pro) == tier && previous.Url is not null)
                        return Result<BillingCheckoutResponse>.Success(
                            new(previous.SessionId, previous.Url, previous.ExpiresAt));

                    await provider.ExpireCheckoutAsync(previous.SessionId, cancellationToken);
                }
            }

            // A new checkout replaces any earlier one, so earlier promotion reservations no longer count.
            await catalog.ReleasePendingAsync(userId, cancellationToken);
            var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
            var trialEligible = priceResolver.IsTrialEligible(settings, subscription);
            var quote = await QuoteLockedAsync(settings, tier, plan, request.CouponCode, userId, trialEligible,
                cancellationToken);
            if (quote is null)
                return Result<BillingCheckoutResponse>.Failure(BillingCatalogErrors.PlanUnavailable);
            if (!string.IsNullOrWhiteSpace(request.CouponCode) &&
                quote.CouponStatus is not (BillingCouponStatus.Applied or BillingCouponStatus.CampaignBetter))
                return Result<BillingCheckoutResponse>.Failure(BillingCatalogErrors.CouponRejected);

            var now = timeProvider.GetUtcNow();
            BillingPromotionRedemptionEntity? redemption = null;
            if (quote.IsDiscounted)
            {
                redemption = new BillingPromotionRedemptionEntity
                {
                    PromotionId = quote.Promotion!.Id,
                    UserId = userId,
                    TenantId = tenantId,
                    Plan = plan,
                    RegularAmount = quote.RegularAmount,
                    DiscountedAmount = quote.FirstPeriodAmount,
                    CreatedAt = now
                };
                await catalog.AddRedemptionAsync(redemption, cancellationToken);
            }

            var checkout = await provider.CreateCheckoutAsync(new ProviderCheckoutRequest(
                subscription.StripeCustomerId!, plan, quote.DurationMonths, quote.RegularAmount,
                quote.FirstPeriodAmount, quote.TrialDays, redemption?.Id,
                StripeIdempotencyKey(userId, key, previousSessionId, quote, redemption?.Id, settings.StripeTaxEnabled),
                tier, settings.StripeTaxEnabled), cancellationToken);
            if (checkout.Url is null)
                return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.ProviderUnavailable);

            if (redemption is not null)
            {
                redemption.CheckoutSessionId = checkout.SessionId;
                redemption.ExpiresAt = checkout.ExpiresAt;
            }
            subscription.SetCheckout(checkout.SessionId, key, plan, tier);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result<BillingCheckoutResponse>.Success(new(checkout.SessionId, checkout.Url, checkout.ExpiresAt));
        }
        catch (BillingProviderException)
        {
            return Result<BillingCheckoutResponse>.Failure(SubscriptionErrors.ProviderUnavailable);
        }
    }

    public async Task<Result<SubscriptionResponse>> ConfirmCheckoutAsync(Guid userId, Guid tenantId,
        ConfirmCheckoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var access = await ValidateAccessAsync(userId, tenantId, cancellationToken);
        if (access is not null)
            return Result<SubscriptionResponse>.Failure(access);

        SubscriptionEntity? changed = null;
        var before = SubscriptionSnapshot.None;
        try
        {
            await using (var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken))
            {
                await subscriptionRepository.LockBillingUserAsync(userId, cancellationToken);
                var subscription = await subscriptionRepository.GetAsync(userId, tenantId, cancellationToken);
                if (subscription?.StripeCustomerId is null)
                    return Result<SubscriptionResponse>.Failure(SubscriptionErrors.CheckoutNotFound);

                var checkout = await provider.GetCheckoutAsync(request.SessionId, cancellationToken);
                if (checkout.CustomerId != subscription.StripeCustomerId)
                    return Result<SubscriptionResponse>.Failure(SubscriptionErrors.CheckoutNotFound);
                if (checkout.Status == "expired")
                    return Result<SubscriptionResponse>.Failure(SubscriptionErrors.CheckoutExpired);

                if (checkout.Status == "complete" && checkout.SubscriptionId is not null)
                {
                    before = SubscriptionSnapshot.Of(subscription, timeProvider.GetUtcNow().UtcDateTime);
                    await SynchronizeAsync(subscription, checkout.SubscriptionId, cancellationToken);
                    await unitOfWork.SaveChangesAsync(cancellationToken);
                    changed = subscription;
                }

                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch (BillingProviderException)
        {
            return Result<SubscriptionResponse>.Failure(SubscriptionErrors.ProviderUnavailable);
        }

        // The webhook may have applied the same checkout first: then nothing changed here and no email is sent twice.
        if (changed is not null && notifier is not null)
            await notifier.SubscriptionChangedAsync(before, changed, BillingChangeSource.Recurring, cancellationToken);

        return await subscriptionService.GetCurrentAsync(userId, tenantId, cancellationToken);
    }

    public async Task<Result<BillingPortalResponse>> CreatePortalAsync(Guid userId, Guid tenantId,
        CancellationToken cancellationToken)
    {
        var access = await ValidateAccessAsync(userId, tenantId, cancellationToken);
        if (access is not null)
            return Result<BillingPortalResponse>.Failure(access);

        var subscription = await subscriptionRepository.GetAsync(userId, tenantId, cancellationToken);
        if (subscription?.StripeCustomerId is null || subscription.StripeSubscriptionId is null)
            return Result<BillingPortalResponse>.Failure(SubscriptionErrors.NoBillingAccount);

        try
        {
            return Result<BillingPortalResponse>.Success(
                await provider.CreatePortalAsync(subscription.StripeCustomerId, cancellationToken));
        }
        catch (BillingProviderException)
        {
            return Result<BillingPortalResponse>.Failure(SubscriptionErrors.ProviderUnavailable);
        }
    }

    public async Task<Result> ProcessWebhookAsync(string payload, string signature,
        CancellationToken cancellationToken)
    {
        if (!provider.Configuration.IsConfigured)
            return Result.Failure(SubscriptionErrors.CheckoutNotConfigured);

        var verified = provider.VerifyWebhook(payload, signature);
        if (!verified.IsSuccess)
            return Result.Failure(verified.Error!);
        if (verified.Value is not { } billingEvent)
            return Result.Success();

        var owner = await subscriptionRepository.GetByStripeCustomerIdAsync(billingEvent.CustomerId, cancellationToken);
        if (owner is null)
            return Result.Success();

        try
        {
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
            await subscriptionRepository.LockBillingUserAsync(owner.UserId, cancellationToken);
            if (await subscriptionRepository.HasWebhookReceiptAsync(billingEvent.EventId, cancellationToken))
                return Result.Success();

            var subscription = await subscriptionRepository.GetAsync(owner.UserId, owner.TenantId, cancellationToken);
            var subscriptionId = billingEvent.SubscriptionId ?? subscription?.StripeSubscriptionId;
            SubscriptionEntity? changed = null;
            var before = SubscriptionSnapshot.None;
            if (subscription is not null && subscriptionId is not null &&
                CanApply(subscription, subscriptionId))
            {
                before = SubscriptionSnapshot.Of(subscription, timeProvider.GetUtcNow().UtcDateTime);
                await SynchronizeAsync(subscription, subscriptionId, cancellationToken);
                changed = subscription;
            }

            await subscriptionRepository.AddWebhookReceiptAsync(
                new StripeWebhookReceiptEntity(billingEvent.EventId, owner.UserId), cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (changed is not null && notifier is not null)
                await notifier.SubscriptionChangedAsync(before, changed, BillingChangeSource.Recurring, cancellationToken);
            return Result.Success();
        }
        catch (BillingProviderException)
        {
            return Result.Failure(SubscriptionErrors.ProviderUnavailable);
        }
    }

    private async Task<AppError?> ValidateAccessAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return TenantErrors.MembershipRequired;
        if (!provider.Configuration.IsConfigured)
            return SubscriptionErrors.CheckoutNotConfigured;
        return await userRepository.GetByIdAsync(userId, cancellationToken) is null
            ? SubscriptionErrors.UserNotFound
            : null;
    }

    private async Task<SubscriptionEntity> GetOrCreateAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken)
    {
        var subscription = await subscriptionRepository.GetAsync(userId, tenantId, cancellationToken);
        if (subscription is not null)
        {
            subscriptionRepository.Update(subscription);
            return subscription;
        }

        subscription = new SubscriptionEntity(userId, tenantId);
        await subscriptionRepository.AddAsync(subscription, cancellationToken);
        return subscription;
    }

    private async Task SynchronizeAsync(SubscriptionEntity subscription, string subscriptionId,
        CancellationToken cancellationToken)
    {
        var remote = await provider.GetSubscriptionAsync(subscriptionId, cancellationToken);
        if (remote.CustomerId != subscription.StripeCustomerId)
            throw new BillingProviderException("Stripe subscription belongs to another customer.");

        subscription.SynchronizeRecurring(remote.SubscriptionId, remote.Plan, remote.Status,
            remote.CancelAtPeriodEnd, IsEntitled(remote) ? remote.PaidThrough : null, remote.Tier,
            remote.PreviousTier, remote.TierChangeAt);
        var now = timeProvider.GetUtcNow();
        if (remote.TrialDays > 0)
            subscription.MarkTrialUsed(now.UtcDateTime);
        subscriptionRepository.Update(subscription);
        // The checkout completed and created this subscription, so its reserved promotion use is final.
        if (remote.RedemptionId is Guid redemptionId)
            await catalog.MarkRedeemedAsync(redemptionId, now, cancellationToken);
    }

    /// <summary>
    /// Access is granted for a paid invoice of the subscription's own price, of the discounted first period
    /// recorded at checkout, for the $0 invoice that opens a Lumora trial, or for the prorated invoice of a plan
    /// change Lumora made. Amounts are compared before tax.
    /// </summary>
    public static bool IsEntitled(ProviderSubscription remote) =>
        remote.PaidThrough is not null && remote.RecurringAmount > 0 &&
        string.Equals(remote.Currency, SubscriptionPlans.Currency, StringComparison.OrdinalIgnoreCase) &&
        (remote.AmountPaid == remote.RecurringAmount ||
         (remote.FirstPeriodAmount is decimal first && first > 0 && remote.AmountPaid == first) ||
         (remote.TrialDays > 0 && remote.Status == "trialing" && remote.AmountPaid == 0m) ||
         (remote.LatestInvoiceReason == "subscription_update" && remote.AmountPaid >= 0m));

    /// <summary>
    /// Quotes again while holding the chosen promotion's lock, so two checkouts cannot both take its last use.
    /// </summary>
    private async Task<BillingPriceQuote?> QuoteLockedAsync(BillingCatalogSettings settings, SubscriptionTier tier,
        SubscriptionPlan plan, string? couponCode, Guid userId, bool trialEligible, CancellationToken cancellationToken)
    {
        var quote = await priceResolver.QuoteAsync(settings, plan, couponCode, userId, trialEligible,
            cancellationToken, tier);
        for (var attempt = 0; attempt < 3 && quote?.IsDiscounted == true; attempt++)
        {
            var promotionId = quote.Promotion!.Id;
            await catalog.LockPromotionAsync(promotionId, cancellationToken);
            quote = await priceResolver.QuoteAsync(settings, plan, couponCode, userId, trialEligible,
                cancellationToken, tier);
            if (quote?.Promotion?.Id == promotionId || quote?.IsDiscounted != true)
                return quote;
        }
        return quote;
    }

    /// <summary>A Stripe subscription is live (or awaiting payment), so no other purchase may start.</summary>
    internal static bool HasBlockingSubscription(SubscriptionEntity subscription) =>
        subscription.StripeSubscriptionId is not null && subscription.BillingStatus is not null &&
        BlockingStatuses.Contains(subscription.BillingStatus);

    // Late events for an older subscription must not overwrite a newer live subscription.
    private static bool CanApply(SubscriptionEntity subscription, string subscriptionId) =>
        subscription.StripeSubscriptionId is null || subscription.StripeSubscriptionId == subscriptionId ||
        !HasBlockingSubscription(subscription);

    private static string StripeIdempotencyKey(Guid userId, string key, string? previousSessionId,
        BillingPriceQuote quote, Guid? redemptionId, bool automaticTax)
    {
        // The offer is part of the key so a changed price, coupon or trial never collides with an earlier request.
        var source = $"{userId:N}:{key}:{previousSessionId ?? "first"}:{quote.Tier}:{quote.Plan}:{quote.RegularAmount}:" +
            $"{quote.FirstPeriodAmount}:{quote.TrialDays}:{redemptionId:N}:{automaticTax}";
        return $"lumora-checkout:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)))}";
    }
}
