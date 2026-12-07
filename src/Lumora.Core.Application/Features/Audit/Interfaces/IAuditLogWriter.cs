using Lumora.Core.Application.Features.Audit.Contracts;

namespace Lumora.Core.Application.Features.Audit.Interfaces;

public interface IAuditLogWriter
{
    Task WriteAsync(AuditLogEntry entry, CancellationToken cancellationToken);
}