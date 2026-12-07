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
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Features.Billing;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

public sealed class SubscriptionChangeService(
    ISubscriptionRepository subscriptions,
    IStripeBillingProvider provider,
    IBillingPriceResolver priceResolver,
    ITenantMembershipService membership,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    IBillingNotifier? notifier = null) : ISubscriptionChangeService
{
    public const string StripeMethod = "Stripe";
    public const string TransferMethod = "BankTransfer";

    public async Task<Result<SubscriptionChangePreviewResponse>> PreviewAsync(Guid userId, Guid tenantId,
        ChangeSubscriptionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (tenantId == Guid.Empty || !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<SubscriptionChangePreviewResponse>.Failure(TenantErrors.MembershipRequired);
        var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
        var subscription = await subscriptions.GetAsync(userId, tenantId, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var planned = Plan(subscription, settings, request, now);
        if (!planned.IsSuccess) return Result<SubscriptionChangePreviewResponse>.Failure(planned.Error!);
        var change = planned.Value!;

        if (change.ViaStripe)
        {
            if (change.Kind == SubscriptionChangeKind.Downgrade)
                return Result<SubscriptionChangePreviewResponse>.Success(new(change.Kind, change.Tier, change.Plan, 0m,
                    SubscriptionPlans.Currency, subscription!.ExpiresAt, StripeMethod));
            try
            {
                var amount = await provider.PreviewChangeAsync(ToProvider(subscription!, change, settings, "preview"),
                    cancellationToken);
                return Result<SubscriptionChangePreviewResponse>.Success(new(change.Kind, change.Tier, change.Plan,
                    amount, SubscriptionPlans.Currency, now, StripeMethod));
            }
            catch (BillingProviderException)
            {
                return Result<SubscriptionChangePreviewResponse>.Failure(SubscriptionErrors.ProviderUnavailable);
            }
        }

        if (change.Kind == SubscriptionChangeKind.Downgrade)
            return Result<SubscriptionChangePreviewResponse>.Failure(SubscriptionTierErrors.ChangeNeedsTransfer);
        var usd = TransferUpgradeAmount(settings, subscription!, change.Tier, now);
        return Result<SubscriptionChangePreviewResponse>.Success(new(change.Kind, change.Tier, change.Plan, usd,
            SubscriptionPlans.Currency, now, TransferMethod, TransferVnd(settings, usd)));
    }

    public async Task<Result<SubscriptionResponse>> ChangeAsync(Guid userId, Guid tenantId,
        ChangeSubscriptionRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = idempotencyKey?.Trim();
        if (string.IsNullOrWhiteSpace(key))
            return Result<SubscriptionResponse>.Failure(SubscriptionErrors.IdempotencyKeyRequired);
        if (key.Length > PaymentLimits.MaxIdempotencyKeyLength)
            return Result<SubscriptionResponse>.Failure(SubscriptionErrors.IdempotencyKeyTooLong);
        if (tenantId == Guid.Empty || !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<SubscriptionResponse>.Failure(TenantErrors.MembershipRequired);
        if (!provider.Configuration.IsConfigured)
            return Result<SubscriptionResponse>.Failure(SubscriptionErrors.CheckoutNotConfigured);

        try
        {
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
            await subscriptions.LockBillingUserAsync(userId, cancellationToken);
            var settings = await priceResolver.GetSettingsAsync(tenantId, cancellationToken);
            var subscription = await subscriptions.GetAsync(userId, tenantId, cancellationToken);
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var planned = Plan(subscription, settings, request, now);
            if (!planned.IsSuccess) return Result<SubscriptionResponse>.Failure(planned.Error!);
            var change = planned.Value!;
            if (!change.ViaStripe)
                return Result<SubscriptionResponse>.Failure(SubscriptionTierErrors.ChangeNeedsTransfer);

            await provider.ChangeSubscriptionAsync(ToProvider(subscription!, change, settings, key), cancellationToken);
            var before = SubscriptionSnapshot.Of(subscription, now);
            subscriptions.Update(subscription!);
            if (change.Kind == SubscriptionChangeKind.Downgrade)
            {
                subscription!.ScheduleTier(change.Tier, subscription.ExpiresAt, now);
            }
            else
            {
                var remote = await provider.GetSubscriptionAsync(subscription!.StripeSubscriptionId!, cancellationToken);
                subscription.SynchronizeRecurring(remote.SubscriptionId, remote.Plan, remote.Status,
                    remote.CancelAtPeriodEnd, RecurringBillingService.IsEntitled(remote) ? remote.PaidThrough : null,
                    remote.Tier, remote.PreviousTier, remote.TierChangeAt);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            if (notifier is not null)
                await notifier.SubscriptionChangedAsync(before, subscription, BillingChangeSource.PlanChange, cancellationToken);
            return Result<SubscriptionResponse>.Success(SubscriptionService.ToSubscriptionResponse(userId, subscription));
        }
        catch (BillingProviderException exception)
        {
            return Result<SubscriptionResponse>.Failure(exception.PaymentDeclined
                ? SubscriptionTierErrors.ChangePaymentFailed
                : SubscriptionErrors.ProviderUnavailable);
        }
    }

    /// <summary>The prorated upgrade charge (USD, before VAT) for an account that pays by transfer.</summary>
    public static decimal TransferUpgradeAmount(BillingCatalogSettings settings, SubscriptionEntity subscription,
        SubscriptionTier target, DateTime now) =>
        BillingPricingRules.UpgradeCharge(settings.MonthlyPriceOf(subscription.TierAt(now)),
            settings.MonthlyPriceOf(target), now, subscription.ExpiresAt);

    /// <summary>The VND transfer amount for a USD price, VAT included when enabled.</summary>
    public static decimal TransferVnd(BillingCatalogSettings settings, decimal usd) =>
        BillingPricingRules.ToVnd(settings.TransferVatEnabled
            ? BillingPricingRules.WithVat(usd, settings.TransferVatPercent)
            : usd, settings.VndPerUsd);

    public static int Rank(SubscriptionTier tier) => (int)tier;

    internal sealed record PlannedChange(SubscriptionChangeKind Kind, SubscriptionTier Tier, SubscriptionPlan Plan,
        bool ViaStripe);

    /// <summary>Decides what a change is: an upgrade (a dearer tier, or a longer period by card) or a downgrade.</summary>
    internal static Result<PlannedChange> Plan(SubscriptionEntity? subscription, BillingCatalogSettings settings,
        ChangeSubscriptionRequest request, DateTime now)
    {
        if (request.Tier is not { } tier || !BillingPricingRules.IsPaid(tier))
            return Result<PlannedChange>.Failure(SubscriptionTierErrors.InvalidTier);
        if (subscription is null || subscription.TierAt(now) is var current && current == SubscriptionTier.Free)
            return Result<PlannedChange>.Failure(SubscriptionTierErrors.NoActiveSubscription);
        var plan = request.Plan ?? subscription.Plan;
        if (!SubscriptionPlans.IsSupported(plan))
            return Result<PlannedChange>.Failure(SubscriptionErrors.InvalidPlan);
        if (!settings.IsEnabled(tier, plan))
            return Result<PlannedChange>.Failure(BillingCatalogErrors.PlanUnavailable);

        var viaStripe = RecurringBillingService.HasBlockingSubscription(subscription);
        var tierMove = Rank(tier).CompareTo(Rank(current));
        var periodMove = BillingPricingRules.MonthsOf(plan).CompareTo(BillingPricingRules.MonthsOf(subscription.Plan));
        SubscriptionChangeKind kind;
        if (tierMove > 0 || (tierMove == 0 && periodMove > 0 && viaStripe))
            kind = SubscriptionChangeKind.Upgrade;
        else if (tierMove == 0 && (periodMove == 0 || !viaStripe))
            return Result<PlannedChange>.Failure(SubscriptionTierErrors.NoChange);
        else
            kind = SubscriptionChangeKind.Downgrade;

        if (viaStripe && kind == SubscriptionChangeKind.Downgrade && plan != subscription.Plan)
            return Result<PlannedChange>.Failure(SubscriptionTierErrors.PeriodChangeNotSupported);
        // Without a card on file the period stays; only the tier changes.
        if (!viaStripe) plan = subscription.Plan;
        return Result<PlannedChange>.Success(new(kind, tier, plan, viaStripe));
    }

    private static ProviderSubscriptionChange ToProvider(SubscriptionEntity subscription, PlannedChange change,
        BillingCatalogSettings settings, string key)
    {
        var amount = settings.PriceOf(change.Tier, change.Plan);
        var source = $"{subscription.UserId:N}:{key}:{change.Tier}:{change.Plan}:{amount}:{change.Kind}";
        var idempotency = "lumora-change:" +
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
        return new(subscription.StripeSubscriptionId!, change.Tier, change.Plan,
            BillingPricingRules.MonthsOf(change.Plan), amount, change.Kind == SubscriptionChangeKind.Upgrade,
            subscription.TierAt(DateTime.UtcNow), settings.StripeTaxEnabled, idempotency);
    }
}
