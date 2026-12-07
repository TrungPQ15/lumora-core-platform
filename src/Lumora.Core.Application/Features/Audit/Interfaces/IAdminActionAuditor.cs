namespace Lumora.Core.Application.Features.Audit.Interfaces;

/// <summary>Records a committed administrative change in the current tenant's audit log.</summary>
public interface IAdminActionAuditor
{
    /// <summary>False when the caller has no user and tenant to attribute the change to.</summary>
    bool CanAudit { get; }
    Task RecordAsync(string action, string entityType, Guid? entityId, object? metadata,
        CancellationToken cancellationToken);
}
