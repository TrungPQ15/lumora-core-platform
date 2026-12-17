using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>One-time plan payments by bank transfer (VietQR), confirmed by the bank-feed webhook.</summary>
public interface IBankTransferService
{
    Task<BankTransferConfigResponse> GetConfigAsync(Guid? tenantId, CancellationToken cancellationToken);

    /// <summary>Creates (or returns, for a repeated idempotency key) a transfer with its amount, code and QR.</summary>
    Task<Result<BankTransferResponse>> StartAsync(Guid userId, Guid tenantId, StartBankTransferRequest request,
        string? idempotencyKey, string? correlationId, CancellationToken cancellationToken);

    Task<Result<BankTransferResponse>> GetAsync(Guid userId, Guid paymentId, CancellationToken cancellationToken);

    Task<Result<BankTransferResponse>> CancelAsync(Guid userId, Guid paymentId, string? correlationId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Records one bank-feed transaction once and, when it pays a pending transfer, activates the plan.
    /// Fails only for a wrong key or a malformed transaction.
    /// </summary>
    Task<Result<BankTransferWebhookResult>> ProcessWebhookAsync(string? authorization, SePayTransaction? transaction,
        string? correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// Authenticates a raw SePay delivery (HMAC-SHA256 signature or API key, whichever is configured) and then
    /// handles its transaction as <see cref="ProcessWebhookAsync(string?, SePayTransaction?, string?, CancellationToken)"/>.
    /// </summary>
    Task<Result<BankTransferWebhookResult>> ProcessWebhookAsync(SePayWebhookDelivery delivery, string? correlationId,
        CancellationToken cancellationToken);
}
