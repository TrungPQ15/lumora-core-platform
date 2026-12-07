using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>
/// One transaction the bank feed reported. The provider transaction id is unique, so webhook retries and
/// replays are recorded once; unmatched money stays here for reconciliation.
/// </summary>
public sealed class BankTransferReceiptEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Provider { get; set; } = string.Empty;
    public string ProviderTransactionId { get; set; } = string.Empty;
    public string Gateway { get; set; } = string.Empty;
    public string AccountNumber { get; set; } = string.Empty;
    public string TransferType { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    /// <summary>The payment code found in the memo, upper-case, or null.</summary>
    public string? PaymentCode { get; set; }
    /// <summary>The bank memo, truncated to the column length.</summary>
    public string Content { get; set; } = string.Empty;
    public string? ReferenceCode { get; set; }
    /// <summary>The provider's transaction time as sent (Vietnam time, no offset).</summary>
    public string? TransactionDate { get; set; }
    public BankTransferReceiptOutcome Outcome { get; set; }
    public Guid? PaymentId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
}
