using Lumora.Core.Application.Features.Billing.Models;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>Turns the catalog, live campaigns and an optional coupon into the price of a new subscription.</summary>
public interface IBillingPriceResolver
{
    /// <summary>
    /// The billing settings in force in <paramref name="tenantId"/>: the tenant's own when it keeps them, otherwise the
    /// platform's (also for a null tenant).
    /// </summary>
    Task<BillingCatalogSettings> GetSettingsAsync(Guid? tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// The price of <paramref name="tier"/> for <paramref name="plan"/>, or null when it is not offered.
    /// <paramref name="userId"/> excludes promotions that account already redeemed; null prices anonymously.
    /// </summary>
    Task<BillingPriceQuote?> QuoteAsync(BillingCatalogSettings settings, SubscriptionPlan plan, string? couponCode,
        Guid? userId, bool trialEligible, CancellationToken cancellationToken,
        SubscriptionTier tier = SubscriptionTier.Pro);

    /// <summary>A trial is offered when enabled and the account never had paid or trial access.</summary>
    bool IsTrialEligible(BillingCatalogSettings settings, SubscriptionEntity? subscription);
}
