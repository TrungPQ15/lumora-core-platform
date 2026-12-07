using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Billing.Errors;

public static class BankTransferErrors
{
    public static readonly AppError Unavailable = new("BILLING_TRANSFER_UNAVAILABLE",
        "Bank transfer is not available right now. Pay by card or try again later.", ErrorType.Conflict);
    public static readonly AppError InvalidWebhookKey = new("BANK_TRANSFER_INVALID_WEBHOOK_KEY",
        "The bank-feed webhook key is missing or wrong.", ErrorType.Unauthorized);
    public static readonly AppError InvalidWebhookPayload = new("BANK_TRANSFER_INVALID_WEBHOOK_PAYLOAD",
        "The bank-feed transaction is malformed.", ErrorType.Validation);
    public static readonly AppError NotCancellable = new("BILLING_TRANSFER_CLOSED",
        "This transfer is no longer pending.", ErrorType.Conflict);
    public static readonly AppError InvalidReceiptQuery = new("BANK_TRANSFER_INVALID_RECEIPT_QUERY",
        "Choose a listed view and a search of at most 100 characters.", ErrorType.Validation);
}
