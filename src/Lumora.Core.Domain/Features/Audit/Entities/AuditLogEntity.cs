using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public sealed class AuditLogEntity
{
    private AuditLogEntity()
    {
    }

    public AuditLogEntity(
        Guid tenantId,
        Guid? userId,
        string action,
        string entityType,
        Guid? entityId,
        AuditOutcome outcome,
        string? ipAddress,
        string? userAgent,
        string? correlationId,
        JsonDocument? metadata)
    {
        Id = Guid.CreateVersion7();
        TenantId = tenantId;
        UserId = userId;
        Action = action;
        EntityType = entityType;
        EntityId = entityId;
        Outcome = outcome;
        IpAddress = ipAddress;
        UserAgent = userAgent;
        CorrelationId = correlationId;
        Metadata = metadata;
        CreatedAt = DateTime.UtcNow;
    }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid? UserId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public string EntityType { get; private set; } = string.Empty;
    public Guid? EntityId { get; private set; }
    public AuditOutcome Outcome { get; private set; }
    public string? IpAddress { get; private set; }
    public string? UserAgent { get; private set; }
    public string? CorrelationId { get; private set; }
    public JsonDocument? Metadata { get; private set; }
    public DateTime CreatedAt { get; private set; }

}