using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Services;

public interface ISubscriptionService
{
    /// <summary>The account's subscription in <paramref name="tenantId"/> (none when no tenant is chosen).</summary>
    Task<Result<SubscriptionResponse>> GetCurrentAsync(
      Guid userId,
      Guid? tenantId,
      CancellationToken cancellationToken);

    Task<Result<PaymentResponse>> StartUpgradeAsync(
      Guid userId,
      Guid tenantId,
      StartUpgradeRequest request,
      string? idempotencyKey,
      string? correlationId,
      CancellationToken cancellationToken);

    Task<Result<PaymentResponse>> CompletePaymentAsync(
      Guid userId,
      Guid tenantId,
      Guid paymentId,
      CompletePaymentRequest request,
      string? correlationId,
      CancellationToken cancellationToken);
}
