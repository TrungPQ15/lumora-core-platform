using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

public class PaymentAuditLogEntity
{
    private PaymentAuditLogEntity()
    {
    }

    public PaymentAuditLogEntity(
      Guid paymentId,
      Guid userId,
      string idempotencyKey,
      PaymentAuditAction action,
      PaymentStatus? fromStatus,
      PaymentStatus? toStatus,
      string? message,
      string? correlationId,
      Guid? tenantId = null)
    {
        TenantId = tenantId;
        PaymentId = paymentId;
        UserId = userId;
        IdempotencyKey = idempotencyKey;
        Action = action;
        FromStatus = fromStatus;
        ToStatus = toStatus;
        Message = message;
        CorrelationId = correlationId;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid? TenantId { get; private set; }
    public Guid PaymentId { get; private set; }
    public Guid UserId { get; private set; }
    public string IdempotencyKey { get; private set; } = string.Empty;
    public PaymentAuditAction Action { get; private set; }
    public PaymentStatus? FromStatus { get; private set; }
    public PaymentStatus? ToStatus { get; private set; }
    public string? Message { get; private set; }
    public string? CorrelationId { get; private set; }
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;

}
