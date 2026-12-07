using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Audit.Contracts;

namespace Lumora.Core.Application.Features.Audit.Interfaces;

public interface IAuditLogQueryService
{
    Task<Result<AuditLogPageResponse>> ListAsync(
        Guid tenantId, Guid userId, AuditLogQuery query, CancellationToken cancellationToken);
}
