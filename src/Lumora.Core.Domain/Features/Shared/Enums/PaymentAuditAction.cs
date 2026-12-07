namespace Lumora.Core.Domain.Enums;

public enum PaymentAuditAction
{
    Created,
    IdempotencyReplay,
    IdempotencyConflict,
    Succeeded,
    Failed,
    /// <summary>An admin set the plan by hand.</summary>
    ManualGrant
}
