using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

/// <summary>Bank-transfer payments by code and the bank-feed receipts that pay them.</summary>
public interface IBankTransferRepository
{
    Task<bool> PaymentCodeExistsAsync(string paymentCode, CancellationToken cancellationToken);
    /// <summary>The payment with this code, tracked for update.</summary>
    Task<PaymentEntity?> GetByPaymentCodeAsync(string paymentCode, CancellationToken cancellationToken);
    /// <summary>The user's bank-transfer payments that are still pending, tracked for update.</summary>
    Task<IReadOnlyList<PaymentEntity>> ListPendingTransfersAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> ReceiptExistsAsync(string provider, string providerTransactionId, CancellationToken cancellationToken);
    Task AddReceiptAsync(BankTransferReceiptEntity receipt, CancellationToken cancellationToken);

    /// <summary>
    /// Receipts newest first, optionally narrowed to some outcomes and a search over the code, memo, bank
    /// reference and payer email, with the number of receipts per outcome under the same search.
    /// </summary>
    Task<BankTransferReceiptPage> ListReceiptsAsync(BankTransferReceiptFilter filter,
        CancellationToken cancellationToken);
}

public sealed record BankTransferReceiptFilter(
    IReadOnlyCollection<BankTransferReceiptOutcome>? Outcomes, string? Search, int Page, int PageSize);

/// <summary>A receipt with the payment it was matched to (by code) and that payment's user, when any.</summary>
public sealed record BankTransferReceiptRow(
    BankTransferReceiptEntity Receipt,
    Guid? PaymentId,
    PaymentStatus? PaymentStatus,
    decimal? ExpectedAmount,
    SubscriptionPlan? Plan,
    Guid? UserId,
    string? UserEmail,
    string? UserName);

public sealed record BankTransferReceiptPage(
    IReadOnlyList<BankTransferReceiptRow> Items,
    int TotalItems,
    IReadOnlyDictionary<BankTransferReceiptOutcome, int> Counts);
