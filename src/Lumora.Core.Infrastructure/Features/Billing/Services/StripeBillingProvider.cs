using Lumora.Core.Application.Common;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Billing.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Globalization;
using Stripe;
using CheckoutSession = Stripe.Checkout.Session;
using CheckoutSessionService = Stripe.Checkout.SessionService;
using PortalSessionService = Stripe.BillingPortal.SessionService;

namespace Lumora.Core.Infrastructure.Features.Billing.Services;

public sealed class StripeBillingProvider(
    IOptions<StripeBillingOptions> options,
    ILogger<StripeBillingProvider> logger) : IStripeBillingProvider
{
    private const string PlanMetadataKey = "lumora_plan";
    private const string UserMetadataKey = "lumora_user_id";
    private const string RecurringMetadataKey = "lumora_recurring_cents";
    private const string FirstMetadataKey = "lumora_first_cents";
    private const string TrialMetadataKey = "lumora_trial_days";
    private const string RedemptionMetadataKey = "lumora_redemption_id";
    private const string TierMetadataKey = "lumora_tier";
    private const string PreviousTierMetadataKey = "lumora_previous_tier";
    private const string TierChangeAtMetadataKey = "lumora_tier_change_at";
    private static readonly HashSet<string> HandledEvents =
    [
        "checkout.session.completed", "customer.subscription.created", "customer.subscription.updated",
        "customer.subscription.deleted", "invoice.paid", "invoice.payment_failed"
    ];

    private readonly StripeBillingOptions _options = options.Value;
    private StripeClient? _client;

    public BillingCheckoutConfigResponse Configuration => new("Stripe", true, _options.IsConfigured);

    public Task<string> CreateCustomerAsync(Guid userId, CancellationToken cancellationToken) =>
        CallAsync(async () => (await new CustomerService(Client).CreateAsync(new CustomerCreateOptions
        {
            Metadata = new Dictionary<string, string> { [UserMetadataKey] = userId.ToString() }
        }, new RequestOptions { IdempotencyKey = $"lumora-customer:{userId:N}" }, cancellationToken)).Id);

    public Task<ProviderCheckout> CreateCheckoutAsync(ProviderCheckoutRequest request,
        CancellationToken cancellationToken) => CallAsync(async () =>
    {
        var recurring = ToMinorUnits(request.RecurringAmount);
        var first = ToMinorUnits(request.FirstPeriodAmount);
        var trialDays = request.TrialDays is > 0 ? request.TrialDays : null;
        var metadata = new Dictionary<string, string>
        {
            [PlanMetadataKey] = request.Plan.ToString(),
            [TierMetadataKey] = request.Tier.ToString(),
            [RecurringMetadataKey] = recurring.ToString(CultureInfo.InvariantCulture),
            [FirstMetadataKey] = first.ToString(CultureInfo.InvariantCulture)
        };
        if (trialDays is int days) metadata[TrialMetadataKey] = days.ToString(CultureInfo.InvariantCulture);
        if (request.RedemptionId is Guid redemption) metadata[RedemptionMetadataKey] = redemption.ToString();

        List<Stripe.Checkout.SessionDiscountOptions>? discounts = null;
        if (first < recurring)
        {
            // With a trial the first invoice is $0, so the discount must outlive it but end before the renewal.
            var coupon = await EnsureCouponAsync(recurring - first,
                trialDays is null ? null : request.DurationMonths, cancellationToken);
            discounts = [new Stripe.Checkout.SessionDiscountOptions { Coupon = coupon }];
        }

        var baseUrl = _options.AppBaseUrl.TrimEnd('/');
        var session = await new CheckoutSessionService(Client).CreateAsync(new Stripe.Checkout.SessionCreateOptions
        {
            Mode = "subscription",
            Customer = request.CustomerId,
            // Access is granted only for full USD plan payments, so keep Stripe from converting currency.
            AdaptivePricing = new Stripe.Checkout.SessionAdaptivePricingOptions { Enabled = false },
            AllowedPaymentMethodTypes = ["card"],
            // A trial still collects a card so the first period can be charged when it ends.
            PaymentMethodCollection = "always",
            Discounts = discounts,
            // Prices exclude tax; with Stripe Tax on, Stripe adds it from the billing address it collects.
            AutomaticTax = request.AutomaticTax ? new Stripe.Checkout.SessionAutomaticTaxOptions { Enabled = true } : null,
            BillingAddressCollection = request.AutomaticTax ? "required" : null,
            CustomerUpdate = request.AutomaticTax
                ? new Stripe.Checkout.SessionCustomerUpdateOptions { Address = "auto", Name = "auto" }
                : null,
            SuccessUrl = $"{baseUrl}/billing?checkout=success&session_id={{CHECKOUT_SESSION_ID}}",
            CancelUrl = $"{baseUrl}/billing?checkout=cancelled",
            Metadata = metadata,
            SubscriptionData = new Stripe.Checkout.SessionSubscriptionDataOptions
            {
                Metadata = metadata,
                TrialPeriodDays = trialDays,
                TrialSettings = trialDays is null ? null : new Stripe.Checkout.SessionSubscriptionDataTrialSettingsOptions
                {
                    EndBehavior = new Stripe.Checkout.SessionSubscriptionDataTrialSettingsEndBehaviorOptions
                    {
                        MissingPaymentMethod = "cancel"
                    }
                }
            },
            LineItems =
            [
                new Stripe.Checkout.SessionLineItemOptions
                {
                    Quantity = 1,
                    PriceData = new Stripe.Checkout.SessionLineItemPriceDataOptions
                    {
                        Currency = SubscriptionPlans.Currency.ToLowerInvariant(),
                        UnitAmount = recurring,
                        TaxBehavior = "exclusive",
                        Recurring = new Stripe.Checkout.SessionLineItemPriceDataRecurringOptions
                        {
                            Interval = "month",
                            IntervalCount = request.DurationMonths
                        },
                        ProductData = new Stripe.Checkout.SessionLineItemPriceDataProductDataOptions
                        {
                            Name = $"Lumora {request.Tier}",
                            Metadata = new Dictionary<string, string> { [PlanMetadataKey] = request.Plan.ToString() }
                        }
                    }
                }
            ]
        }, new RequestOptions { IdempotencyKey = request.IdempotencyKey }, cancellationToken);
        return ToCheckout(session);
    });

    /// <summary>Returns a reusable fixed-amount USD coupon, creating it on first use.</summary>
    private async Task<string> EnsureCouponAsync(long amountOff, int? repeatingMonths,
        CancellationToken cancellationToken)
    {
        var id = repeatingMonths is int months
            ? $"lumora_off_{amountOff}_m{months}"
            : $"lumora_off_{amountOff}_once";
        var service = new CouponService(Client);
        try
        {
            return (await service.GetAsync(id, cancellationToken: cancellationToken)).Id;
        }
        catch (StripeException exception) when (exception.StripeError?.Code == "resource_missing")
        {
        }

        try
        {
            return (await service.CreateAsync(new CouponCreateOptions
            {
                Id = id,
                AmountOff = amountOff,
                Currency = SubscriptionPlans.Currency.ToLowerInvariant(),
                Duration = repeatingMonths is null ? "once" : "repeating",
                DurationInMonths = repeatingMonths,
                Name = "First-period discount"
            }, new RequestOptions { IdempotencyKey = $"lumora-coupon:{id}" }, cancellationToken)).Id;
        }
        catch (StripeException exception) when (exception.StripeError?.Code == "resource_already_exists")
        {
            return id;
        }
    }

    public Task<ProviderCheckout> GetCheckoutAsync(string sessionId, CancellationToken cancellationToken) =>
        CallAsync(async () => ToCheckout(await new CheckoutSessionService(Client).GetAsync(
            sessionId, cancellationToken: cancellationToken)));

    public Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken) =>
        CallAsync(async () => await new CheckoutSessionService(Client).ExpireAsync(
            sessionId, cancellationToken: cancellationToken));

    public Task<ProviderSubscription> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken) =>
        CallAsync(async () =>
        {
            var subscription = await new SubscriptionService(Client).GetAsync(subscriptionId,
                new SubscriptionGetOptions { Expand = ["latest_invoice"] }, cancellationToken: cancellationToken);
            if (subscription.Livemode)
            {
                throw new BillingProviderException("Live Stripe subscriptions are not accepted.");
            }

            var item = subscription.Items?.Data?.Count == 1
                ? subscription.Items.Data[0]
                : throw new BillingProviderException("Stripe subscription has an unexpected item set.");
            var plan = ResolvePlan(subscription.Metadata, item.Price);
            var invoice = subscription.LatestInvoice;
            var invoicePaid = invoice?.Status == "paid" && subscription.Status is "active" or "trialing";
            var metadata = subscription.Metadata ?? new Dictionary<string, string>();
            return new ProviderSubscription(subscription.Id, subscription.CustomerId, plan, subscription.Status,
                // Flexible billing mode schedules portal cancellations through cancel_at instead.
                subscription.CancelAtPeriodEnd || subscription.CancelAt.HasValue,
                invoicePaid ? invoice!.Id : null,
                invoicePaid ? DateTime.SpecifyKind(item.CurrentPeriodEnd, DateTimeKind.Utc) : null,
                // Compare before tax: Stripe Tax adds tax on top of Lumora's prices.
                invoicePaid ? (invoice!.TotalExcludingTax ?? invoice.AmountPaid) / 100m : 0m,
                invoice?.Currency ?? item.Price?.Currency ?? string.Empty,
                item.Price!.UnitAmount!.Value / 100m,
                ReadLong(metadata, FirstMetadataKey) is long first ? first / 100m : null,
                (int)(ReadLong(metadata, TrialMetadataKey) ?? 0),
                metadata.TryGetValue(RedemptionMetadataKey, out var redemption) &&
                Guid.TryParse(redemption, out var redemptionId) ? redemptionId : null,
                ReadTier(metadata, TierMetadataKey) ?? SubscriptionTier.Pro,
                ReadTier(metadata, PreviousTierMetadataKey),
                ReadLong(metadata, TierChangeAtMetadataKey) is long at and > 0
                    ? DateTimeOffset.FromUnixTimeSeconds(at).UtcDateTime
                    : null,
                invoice?.BillingReason);
        });

    public Task<decimal> PreviewChangeAsync(ProviderSubscriptionChange change, CancellationToken cancellationToken) =>
        CallAsync(async () =>
        {
            var subscription = await new SubscriptionService(Client).GetAsync(change.SubscriptionId,
                cancellationToken: cancellationToken);
            var item = SingleItem(subscription);
            var preview = await new InvoiceService(Client).CreatePreviewAsync(new InvoiceCreatePreviewOptions
            {
                Customer = subscription.CustomerId,
                Subscription = subscription.Id,
                AutomaticTax = change.AutomaticTax ? new InvoiceAutomaticTaxOptions { Enabled = true } : null,
                SubscriptionDetails = new InvoiceSubscriptionDetailsOptions
                {
                    ProrationBehavior = change.Immediate ? "always_invoice" : "none",
                    Items =
                    [
                        new InvoiceSubscriptionDetailsItemOptions
                        {
                            Id = item.Id,
                            PriceData = new InvoiceSubscriptionDetailsItemPriceDataOptions
                            {
                                Currency = SubscriptionPlans.Currency.ToLowerInvariant(),
                                Product = item.Price.ProductId,
                                UnitAmount = ToMinorUnits(change.RecurringAmount),
                                TaxBehavior = "exclusive",
                                Recurring = new InvoiceSubscriptionDetailsItemPriceDataRecurringOptions
                                {
                                    Interval = "month",
                                    IntervalCount = change.DurationMonths
                                }
                            }
                        }
                    ]
                }
            }, cancellationToken: cancellationToken);
            return change.Immediate ? (preview.TotalExcludingTax ?? preview.AmountDue) / 100m : 0m;
        });

    public Task ChangeSubscriptionAsync(ProviderSubscriptionChange change, CancellationToken cancellationToken) =>
        CallAsync(async () =>
        {
            var service = new SubscriptionService(Client);
            var subscription = await service.GetAsync(change.SubscriptionId, cancellationToken: cancellationToken);
            if (subscription.Livemode)
                throw new BillingProviderException("Live Stripe subscriptions are not accepted.");
            var item = SingleItem(subscription);
            // Stripe merges metadata; an empty value removes a key.
            var metadata = new Dictionary<string, string>
            {
                [PlanMetadataKey] = change.Plan.ToString(),
                [TierMetadataKey] = change.Tier.ToString(),
                [RecurringMetadataKey] = ToMinorUnits(change.RecurringAmount).ToString(CultureInfo.InvariantCulture),
                [PreviousTierMetadataKey] = change.Immediate ? string.Empty : change.PreviousTier.ToString(),
                [TierChangeAtMetadataKey] = change.Immediate
                    ? string.Empty
                    : new DateTimeOffset(DateTime.SpecifyKind(item.CurrentPeriodEnd, DateTimeKind.Utc))
                        .ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            };
            await service.UpdateAsync(subscription.Id, new SubscriptionUpdateOptions
            {
                Metadata = metadata,
                ProrationBehavior = change.Immediate ? "always_invoice" : "none",
                // An upgrade that cannot be paid changes nothing.
                PaymentBehavior = change.Immediate ? "error_if_incomplete" : null,
                AutomaticTax = change.AutomaticTax ? new SubscriptionAutomaticTaxOptions { Enabled = true } : null,
                Items =
                [
                    new SubscriptionItemOptions
                    {
                        Id = item.Id,
                        PriceData = new SubscriptionItemPriceDataOptions
                        {
                            Currency = SubscriptionPlans.Currency.ToLowerInvariant(),
                            Product = item.Price.ProductId,
                            UnitAmount = ToMinorUnits(change.RecurringAmount),
                            TaxBehavior = "exclusive",
                            Recurring = new SubscriptionItemPriceDataRecurringOptions
                            {
                                Interval = "month",
                                IntervalCount = change.DurationMonths
                            }
                        }
                    }
                ]
            }, new RequestOptions { IdempotencyKey = change.IdempotencyKey }, cancellationToken);
        });

    private static SubscriptionItem SingleItem(Subscription subscription) =>
        subscription.Items?.Data?.Count == 1
            ? subscription.Items.Data[0]
            : throw new BillingProviderException("Stripe subscription has an unexpected item set.");

    public Task<BillingPortalResponse> CreatePortalAsync(string customerId, CancellationToken cancellationToken) =>
        CallAsync(async () => new BillingPortalResponse((await new PortalSessionService(Client).CreateAsync(
            new Stripe.BillingPortal.SessionCreateOptions
            {
                Customer = customerId,
                ReturnUrl = $"{_options.AppBaseUrl.TrimEnd('/')}/billing"
            }, cancellationToken: cancellationToken)).Url));

    public Result<ProviderBillingEvent?> VerifyWebhook(string payload, string signature)
    {
        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(payload, signature, _options.WebhookSecret,
                throwOnApiVersionMismatch: false);
        }
        catch (StripeException)
        {
            return Result<ProviderBillingEvent?>.Failure(SubscriptionErrors.InvalidWebhook);
        }

        if (stripeEvent.Livemode)
        {
            return Result<ProviderBillingEvent?>.Failure(SubscriptionErrors.InvalidWebhook);
        }

        if (!HandledEvents.Contains(stripeEvent.Type))
        {
            return Result<ProviderBillingEvent?>.Success(null);
        }

        ProviderBillingEvent? billingEvent = stripeEvent.Data.Object switch
        {
            CheckoutSession session when session.CustomerId is not null =>
                new(stripeEvent.Id, session.CustomerId, session.SubscriptionId),
            Subscription subscription => new(stripeEvent.Id, subscription.CustomerId, subscription.Id),
            Invoice invoice when invoice.CustomerId is not null =>
                new(stripeEvent.Id, invoice.CustomerId, invoice.Parent?.SubscriptionDetails?.SubscriptionId),
            _ => null
        };
        return Result<ProviderBillingEvent?>.Success(billingEvent);
    }

    private StripeClient Client => _client ??= _options.IsConfigured
        ? new StripeClient(_options.SecretKey)
        : throw new BillingProviderException("Stripe test billing is not configured.");

    private async Task<T> CallAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (StripeException exception)
        {
            logger.LogWarning("Stripe request failed with {StripeErrorType}/{StripeErrorCode}.",
                exception.StripeError?.Type, exception.StripeError?.Code);
            throw new BillingProviderException("Stripe request failed.", exception,
                paymentDeclined: exception.StripeError?.Type == "card_error");
        }
    }

    private Task CallAsync(Func<Task> action) => CallAsync(async () =>
    {
        await action();
        return true;
    });

    private static ProviderCheckout ToCheckout(CheckoutSession session)
    {
        if (session.Livemode || session.CustomerId is null)
        {
            throw new BillingProviderException("Stripe checkout is not a valid test checkout.");
        }

        return new(session.Id, session.CustomerId, session.SubscriptionId, session.Status, session.Url,
            new DateTimeOffset(DateTime.SpecifyKind(session.ExpiresAt, DateTimeKind.Utc)));
    }

    private static SubscriptionPlan ResolvePlan(IDictionary<string, string>? metadata, Price? price)
    {
        if (metadata is null || !metadata.TryGetValue(PlanMetadataKey, out var value) ||
            !Enum.TryParse<SubscriptionPlan>(value, out var plan) || !SubscriptionPlans.IsSupported(plan) ||
            price?.Recurring?.Interval != "month" ||
            price.Recurring.IntervalCount != SubscriptionPlans.GetDurationInMonths(plan) ||
            // Prices are set by Lumora at checkout and kept for the life of the subscription, so any positive
            // amount is legitimate; the catalog may have changed since.
            price.UnitAmount is not > 0 ||
            !string.Equals(price.Currency, SubscriptionPlans.Currency, StringComparison.OrdinalIgnoreCase))
        {
            throw new BillingProviderException("Stripe subscription price does not match a Lumora plan.");
        }

        return plan;
    }

    private static SubscriptionTier? ReadTier(IDictionary<string, string> metadata, string key) =>
        metadata.TryGetValue(key, out var value) && Enum.TryParse<SubscriptionTier>(value, out var tier) &&
        tier != SubscriptionTier.Free ? tier : null;

    private static long? ReadLong(IDictionary<string, string> metadata, string key) =>
        metadata.TryGetValue(key, out var value) &&
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static long ToMinorUnits(decimal amount) => decimal.ToInt64(decimal.Round(amount * 100m));
}
