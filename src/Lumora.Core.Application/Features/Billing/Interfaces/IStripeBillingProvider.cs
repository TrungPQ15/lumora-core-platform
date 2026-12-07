using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

public interface IStripeBillingProvider
{
    BillingCheckoutConfigResponse Configuration { get; }
    Task<string> CreateCustomerAsync(Guid userId, CancellationToken cancellationToken);
    Task<ProviderCheckout> CreateCheckoutAsync(ProviderCheckoutRequest request, CancellationToken cancellationToken);
    Task<ProviderCheckout> GetCheckoutAsync(string sessionId, CancellationToken cancellationToken);
    Task ExpireCheckoutAsync(string sessionId, CancellationToken cancellationToken);
    Task<ProviderSubscription> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken);
    Task<BillingPortalResponse> CreatePortalAsync(string customerId, CancellationToken cancellationToken);
    /// <summary>The amount (USD, before tax) an immediate change would charge now.</summary>
    Task<decimal> PreviewChangeAsync(ProviderSubscriptionChange change, CancellationToken cancellationToken);
    Task ChangeSubscriptionAsync(ProviderSubscriptionChange change, CancellationToken cancellationToken);
    Result<ProviderBillingEvent?> VerifyWebhook(string payload, string signature);
}
