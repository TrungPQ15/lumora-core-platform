using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;

namespace Lumora.Core.Application.Features.Billing.Interfaces;

/// <summary>Billing admins' view of the bank-feed receipts, to reconcile money that activated nothing.</summary>
public interface IBankTransferReceiptService
{
    Task<Result<BankTransferReceiptListResponse>> ListAsync(BankTransferReceiptQuery query,
        CancellationToken cancellationToken);
}
