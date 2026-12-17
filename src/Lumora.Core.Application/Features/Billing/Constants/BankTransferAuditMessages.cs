namespace Lumora.Core.Application.Features.Billing.Constants;

/// <summary>
/// Payment audit messages Lumora writes itself for bank transfers (2026-12-17). The audit page shows these, so an
/// admin can tell a replaced or cancelled QR code from a real problem; any other message (a provider's error text, for
/// example) stays withheld.
/// </summary>
public static class BankTransferAuditMessages
{
    public const string ReplacedByNewTransfer = "Replaced by a new bank transfer.";
    public const string CancelledByPayer = "Cancelled by the payer.";
    /// <summary>Every other bank-transfer message starts with this (created, received, underpaid).</summary>
    public const string Prefix = "Bank transfer ";

    public static bool IsShown(string? message) =>
        message is ReplacedByNewTransfer or CancelledByPayer ||
        (message is not null && message.StartsWith(Prefix, StringComparison.Ordinal));
}
