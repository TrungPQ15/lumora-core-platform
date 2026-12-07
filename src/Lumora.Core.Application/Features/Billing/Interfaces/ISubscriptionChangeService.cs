using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>
/// Changes a paid plan the way Claude does: an upgrade applies now and charges the difference for the rest of the
/// period; a downgrade applies when the period ends.
/// </summary>
public interface ISubscriptionChangeService
{
    Task<Result<SubscriptionChangePreviewResponse>> PreviewAsync(Guid userId, Guid tenantId,
        ChangeSubscriptionRequest request, CancellationToken cancellationToken);

    /// <summary>Changes a Stripe subscription. Plans paid by transfer upgrade with a bank transfer instead.</summary>
    Task<Result<SubscriptionResponse>> ChangeAsync(Guid userId, Guid tenantId, ChangeSubscriptionRequest request,
        string? idempotencyKey, CancellationToken cancellationToken);
}
