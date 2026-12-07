using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>A first-period percentage discount: an automatic campaign or a coupon code.</summary>
public sealed class BillingPromotionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public BillingPromotionKind Kind { get; set; }
    /// <summary>The tenant whose own billing settings this promotion belongs to; null for the platform's.</summary>
    public Guid? TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>Upper-case code for coupons; null for campaigns.</summary>
    public string? Code { get; set; }
    public int DiscountPercent { get; set; }
    public BillingPromotionPlans Plans { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    /// <summary>Exclusive end; required for campaigns, optional for coupons.</summary>
    public DateTimeOffset? EndsAt { get; set; }
    public int? MaxRedemptions { get; set; }
    public bool IsActive { get; set; } = true;
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }

    public bool IsLive(DateTimeOffset now) =>
        IsActive && StartsAt <= now && (EndsAt is null || now < EndsAt.Value);
}
