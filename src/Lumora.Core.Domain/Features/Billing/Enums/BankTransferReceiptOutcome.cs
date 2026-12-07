namespace Lumora.Core.Domain.Enums;

/// <summary>What Lumora did with one transaction reported by the bank feed.</summary>
public enum BankTransferReceiptOutcome
{
    /// <summary>Matched a pending payment, which succeeded.</summary>
    Matched,
    /// <summary>Matched a payment that had already succeeded (a second transfer with the same code).</summary>
    AlreadyPaid,
    /// <summary>Less than the payment's amount; the payment stays pending for support.</summary>
    Underpaid,
    /// <summary>No payment has this code (or the memo had no code).</summary>
    Unmatched,
    /// <summary>The payment had been cancelled or failed before the money arrived.</summary>
    PaymentClosed,
    /// <summary>Money out, or into another account; recorded only.</summary>
    Ignored
}
