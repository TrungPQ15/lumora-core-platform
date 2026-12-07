using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AuditLogRepository(CoreDbContext context) : IAuditLogRepository
{
    public async Task AddAsync(AuditLogEntity auditLog, CancellationToken cancellationToken)
    {
        await context.AuditLog.AddAsync(auditLog, cancellationToken);
    }
}