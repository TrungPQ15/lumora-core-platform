using System.Text.Json;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Audit.Services;

public sealed class AdminActionAuditor(
    ICurrentUser currentUser, IAuditLogWriter auditLogWriter, ILogger<AdminActionAuditor> logger) : IAdminActionAuditor
{
    public bool CanAudit => currentUser is { IsAuthenticated: true, UserId: not null, TenantId: not null };

    public async Task RecordAsync(string action, string entityType, Guid? entityId, object? metadata,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not Guid userId || currentUser.TenantId is not Guid tenantId) return;
        try
        {
            // The change is already committed, so a client that disconnects now must not cost the audit row.
            await auditLogWriter.WriteAsync(new AuditLogEntry(
                tenantId, userId, action, entityType, entityId, AuditOutcome.Succeeded, null, null, null,
                metadata is null ? null : JsonSerializer.SerializeToDocument(metadata)), CancellationToken.None);
        }
        catch (Exception exception)
        {
            // A missing audit row must not turn a committed change into a failure.
            logger.LogWarning(exception, "Admin audit could not be written for {Action} on {EntityType} {EntityId}.",
                action, entityType, entityId);
        }
    }
}
