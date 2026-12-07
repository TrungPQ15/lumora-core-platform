using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Audit.Services;

public sealed class AuditLogWriter(
    IAuditLogRepository auditLogRepository,
    IUnitOfWork unitOfWork) : IAuditLogWriter
{
    public async Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.TenantId == Guid.Empty)
        {
            throw new ArgumentException("Audit log entries require a tenant ID.", nameof(entry));
        }

        var auditLog = new AuditLogEntity(
            entry.TenantId,
            entry.UserId,
            entry.Action,
            entry.EntityType,
            entry.EntityId,
            entry.Outcome,
            entry.IpAddress,
            entry.UserAgent,
            entry.CorrelationId,
            entry.Metadata);

        await auditLogRepository.AddAsync(auditLog, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}