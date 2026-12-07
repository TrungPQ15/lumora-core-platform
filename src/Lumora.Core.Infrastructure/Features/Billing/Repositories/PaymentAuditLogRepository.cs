using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Infrastructure.Repositories;

public class PaymentAuditLogRepository : BaseRepository<PaymentAuditLogEntity>, IPaymentAuditLogRepository
{
    public PaymentAuditLogRepository(CoreDbContext context) : base(context)
    {
    }
}
