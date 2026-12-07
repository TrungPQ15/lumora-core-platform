using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>
/// Read-only prices for members and the public site, from the billing settings in force in the given tenant (its own,
/// otherwise the platform's).
/// </summary>
public interface IBillingPricingService
{
    /// <summary>Pro's periods only, as before tiers (kept for older clients).</summary>
    Task<IReadOnlyList<SubscriptionPlanResponse>> GetPlansAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);
    /// <summary>Every paid tier with its periods, plus the Free allowance.</summary>
    Task<SubscriptionOffersResponse> GetOffersAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken);
    Task<PublicPricingResponse> GetPublicAsync(Guid? tenantId, CancellationToken cancellationToken);
    Task<Result<BillingQuoteResponse>> QuoteAsync(Guid userId, Guid? tenantId, BillingQuoteRequest request,
        CancellationToken cancellationToken);
}
