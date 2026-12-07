using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public interface IAuditLogRepository
{
    Task AddAsync(AuditLogEntity auditLog, CancellationToken cancellationToken);
}