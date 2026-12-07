namespace Lumora.Core.Domain.Enums;

/// <summary>How a one-time payment is made. Stripe subscriptions are tracked on the subscription, not here.</summary>
public enum PaymentMethod
{
    /// <summary>The legacy local simulation endpoint.</summary>
    Simulated,
    /// <summary>A bank transfer confirmed by the bank-feed webhook (VietQR).</summary>
    BankTransfer,
    /// <summary>Access set by hand by a platform admin, for example after a cash payment.</summary>
    Manual
}
