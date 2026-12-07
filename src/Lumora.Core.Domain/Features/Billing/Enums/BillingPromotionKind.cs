namespace Lumora.Core.Domain.Enums;

/// <summary>How a promotion reaches the learner.</summary>
public enum BillingPromotionKind
{
    /// <summary>Applied automatically to its plans while the campaign window is open.</summary>
    Campaign = 0,
    /// <summary>Applied only when the learner enters its code at checkout.</summary>
    Coupon = 1
}
