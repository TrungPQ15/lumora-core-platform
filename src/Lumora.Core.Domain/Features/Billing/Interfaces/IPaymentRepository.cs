using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IPaymentRepository : IRepository<PaymentEntity>
{
    Task<PaymentEntity?> GetByIdForUserAsync(
      Guid paymentId,
      Guid userId,
      CancellationToken cancellationToken);

    Task<PaymentEntity?> GetByIdempotencyKeyAsync(
      Guid userId,
      Guid tenantId,
      string idempotencyKey,
      CancellationToken cancellationToken);

    /// <summary>An account's payments and grants, newest first.</summary>
    /// <summary>The account's latest payments in one tenant.</summary>
    Task<IReadOnlyList<PaymentEntity>> ListForUserAsync(Guid userId, Guid tenantId, int take, CancellationToken cancellationToken);
}
