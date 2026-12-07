namespace Lumora.Core.Domain.Enums;

public enum BillingRedemptionStatus
{
    /// <summary>Reserved by an open checkout; counts toward the cap until the checkout expires.</summary>
    Pending = 0,
    /// <summary>The checkout completed and created a subscription.</summary>
    Redeemed = 1,
    /// <summary>The checkout was replaced or expired; no longer counted.</summary>
    Released = 2
}
