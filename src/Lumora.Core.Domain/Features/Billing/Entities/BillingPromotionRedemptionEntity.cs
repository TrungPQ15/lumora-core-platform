using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>A checkout that used a promotion. Pending rows reserve a use until their checkout expires.</summary>
public sealed class BillingPromotionRedemptionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid PromotionId { get; set; }
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public string CheckoutSessionId { get; set; } = string.Empty;
    public SubscriptionPlan Plan { get; set; }
    public decimal RegularAmount { get; set; }
    public decimal DiscountedAmount { get; set; }
    public BillingRedemptionStatus Status { get; set; } = BillingRedemptionStatus.Pending;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RedeemedAt { get; set; }
    public BillingPromotionEntity Promotion { get; set; } = null!;
}
