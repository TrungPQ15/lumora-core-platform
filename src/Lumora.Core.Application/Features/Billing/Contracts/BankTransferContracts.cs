using System.Text.Json.Serialization;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Billing.Contracts;

/// <summary>Whether a learner can pay by bank transfer now.</summary>
public sealed record BankTransferConfigResponse(bool Available, string? BankName);

public sealed record StartBankTransferRequest
{
    public SubscriptionPlan? Plan { get; init; }
    public string? CouponCode { get; init; }
    /// <summary>Pro when omitted.</summary>
    public SubscriptionTier? Tier { get; init; }
    /// <summary>Pays the move to <see cref="Tier"/> for the rest of the current period instead of a new period.</summary>
    public bool Upgrade { get; init; }
}

/// <summary>
/// One bank-transfer payment: what to pay, where, with which memo, until when, and its status. The QR image
/// encodes the same account, amount and memo.
/// </summary>
public sealed record BankTransferResponse(
    Guid PaymentId, SubscriptionPlan Plan, int DurationMonths, decimal Amount, string Currency,
    string PaymentCode, string BankName, string AccountNumber, string AccountHolder,
    string QrImageUrl, PaymentStatus Status, DateTime CreatedAt, DateTime ExpiresAt, DateTime? CompletedAt,
    string? FailureReason, SubscriptionTier Tier = SubscriptionTier.Pro, bool IsUpgrade = false,
    decimal? VatPercent = null);

/// <summary>One transaction as SePay posts it (only the fields Lumora uses).</summary>
public sealed record SePayTransaction
{
    [JsonPropertyName("id")] public long Id { get; init; }
    [JsonPropertyName("gateway")] public string? Gateway { get; init; }
    [JsonPropertyName("transactionDate")] public string? TransactionDate { get; init; }
    [JsonPropertyName("accountNumber")] public string? AccountNumber { get; init; }
    [JsonPropertyName("subAccount")] public string? SubAccount { get; init; }
    [JsonPropertyName("code")] public string? Code { get; init; }
    [JsonPropertyName("content")] public string? Content { get; init; }
    [JsonPropertyName("transferType")] public string? TransferType { get; init; }
    [JsonPropertyName("transferAmount")] public decimal TransferAmount { get; init; }
    [JsonPropertyName("referenceCode")] public string? ReferenceCode { get; init; }
}

/// <summary>
/// One SePay webhook delivery as it arrived: its authentication headers (<c>Authorization</c>,
/// <c>X-SePay-Signature</c>, <c>X-SePay-Timestamp</c>) and the raw JSON body, which the signature covers byte for byte.
/// </summary>
public sealed record SePayWebhookDelivery(string? Authorization, string? Signature, string? Timestamp, string Body);

/// <summary>What the webhook did with a transaction; the controller answers SePay the same way for each.</summary>
public sealed record BankTransferWebhookResult(BankTransferReceiptOutcome Outcome, bool Duplicate);

/// <summary>Groups of receipt outcomes billing admins filter by.</summary>
public enum BankTransferReceiptView
{
    All,
    /// <summary>Money that did not activate anything: underpaid, unknown code, already paid or closed payment.</summary>
    NeedsReview,
    Matched,
    /// <summary>Money out, or into another account.</summary>
    Ignored
}

public sealed record BankTransferReceiptQuery
{
    public BankTransferReceiptView? View { get; init; }
    public string? SearchTerm { get; init; }
    public int? Page { get; init; }
    public int? PageSize { get; init; }
}

/// <summary>The payment a receipt's code belongs to and who started it.</summary>
public sealed record BankTransferReceiptPaymentResponse(
    Guid PaymentId, PaymentStatus Status, decimal ExpectedAmount, SubscriptionPlan Plan, Guid UserId,
    string Email, string? Name);

/// <summary>One transaction the bank feed reported, for reconciliation.</summary>
public sealed record BankTransferReceiptResponse(
    Guid Id, string Provider, string ProviderTransactionId, string Gateway, string AccountNumber,
    string TransferType, decimal Amount, string? PaymentCode, string Content, string? ReferenceCode,
    string? TransactionDate, BankTransferReceiptOutcome Outcome, DateTimeOffset ReceivedAt,
    BankTransferReceiptPaymentResponse? Payment);

/// <summary>Receipts per view under the current search.</summary>
public sealed record BankTransferReceiptCountsResponse(int All, int NeedsReview, int Matched, int Ignored);

public sealed record BankTransferReceiptListResponse(
    IReadOnlyList<BankTransferReceiptResponse> Data, int Page, int TotalPages, int PageSize, int TotalItems,
    BankTransferReceiptCountsResponse Counts);
