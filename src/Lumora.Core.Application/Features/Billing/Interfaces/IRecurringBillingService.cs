using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

public interface IRecurringBillingService
{
    BillingCheckoutConfigResponse Configuration { get; }
    /// <summary>
    /// Card checkout as the workspace offers it: <c>IsConfigured</c> is true only when Stripe is configured and the
    /// workspace has card payments on (2026-12-06).
    /// </summary>
    Task<BillingCheckoutConfigResponse> GetConfigurationAsync(Guid? tenantId, CancellationToken cancellationToken);
    Task<Result<BillingCheckoutResponse>> CreateCheckoutAsync(Guid userId, Guid tenantId,
        StartUpgradeRequest request, string? idempotencyKey, CancellationToken cancellationToken);
    Task<Result<SubscriptionResponse>> ConfirmCheckoutAsync(Guid userId, Guid tenantId,
        ConfirmCheckoutRequest request, CancellationToken cancellationToken);
    Task<Result<BillingPortalResponse>> CreatePortalAsync(Guid userId, Guid tenantId,
        CancellationToken cancellationToken);
    Task<Result> ProcessWebhookAsync(string payload, string signature, CancellationToken cancellationToken);
}
