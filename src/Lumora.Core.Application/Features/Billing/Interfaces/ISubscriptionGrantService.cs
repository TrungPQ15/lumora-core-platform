using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>Platform admin view of paid accounts, and setting a plan by hand (for example after a cash payment).</summary>
public interface ISubscriptionGrantService
{
    Task<Result<SubscriberListResponse>> ListAsync(SubscriberQuery query, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<SubscriberPaymentResponse>>> ListPaymentsAsync(Guid userId,
        CancellationToken cancellationToken);
    Task<Result<SubscriberResponse>> GrantAsync(GrantSubscriptionRequest request, string? correlationId,
        CancellationToken cancellationToken);
}
