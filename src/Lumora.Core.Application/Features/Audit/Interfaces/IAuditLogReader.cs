using Lumora.Core.Application.Features.Audit.Contracts;

namespace Lumora.Core.Application.Features.Audit.Interfaces;

public interface IAuditLogReader
{
    Task<AuditLogPageResponse> ListAsync(Guid tenantId, AuditLogQuery query, CancellationToken cancellationToken);
}
