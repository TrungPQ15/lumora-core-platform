using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Infrastructure.Repositories;

public class PaymentRepository : BaseRepository<PaymentEntity>, IPaymentRepository
{
    public PaymentRepository(CoreDbContext context) : base(context)
    {
    }

    public async Task<PaymentEntity?> GetByIdForUserAsync(
      Guid paymentId,
      Guid userId,
      CancellationToken cancellationToken)
    {
        return await _dbSet
            .AsTracking()
          .SingleOrDefaultAsync(
            payment => payment.Id == paymentId && payment.UserId == userId,
            cancellationToken);
    }

    public async Task<PaymentEntity?> GetByIdempotencyKeyAsync(
      Guid userId,
      Guid tenantId,
      string idempotencyKey,
      CancellationToken cancellationToken)
    {
        return await _dbSet
          .AsTracking()
          .Where(payment => payment.UserId == userId &&
              (payment.TenantId == tenantId || payment.TenantId == null) &&
              payment.IdempotencyKey == idempotencyKey)
          .OrderByDescending(payment => payment.TenantId == tenantId)
          .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PaymentEntity>> ListForUserAsync(Guid userId, Guid tenantId, int take,
        CancellationToken cancellationToken) =>
        await _dbSet.AsNoTracking().Where(payment => payment.UserId == userId && payment.TenantId == tenantId)
            .OrderByDescending(payment => payment.CreatedAt).Take(take).ToListAsync(cancellationToken);
}
