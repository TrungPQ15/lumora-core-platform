using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Errors;
using Lumora.Core.Application.Features.Billing.Interfaces;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Billing.Services;

public sealed class BankTransferReceiptService(
    IBankTransferRepository transfers, ITenantMembershipService membership, ICurrentUser currentUser)
    : IBankTransferReceiptService
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;

    internal static readonly BankTransferReceiptOutcome[] NeedsReviewOutcomes =
    [
        BankTransferReceiptOutcome.Underpaid,
        BankTransferReceiptOutcome.Unmatched,
        BankTransferReceiptOutcome.AlreadyPaid,
        BankTransferReceiptOutcome.PaymentClosed
    ];

    public async Task<Result<BankTransferReceiptListResponse>> ListAsync(BankTransferReceiptQuery query,
        CancellationToken cancellationToken)
    {
        if (currentUser is not { IsAuthenticated: true, UserId: Guid userId, TenantId: Guid tenantId } ||
            !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<BankTransferReceiptListResponse>.Failure(BillingCatalogErrors.AccessDenied);

        var view = query.View ?? BankTransferReceiptView.All;
        if (!Enum.IsDefined(view))
            return Result<BankTransferReceiptListResponse>.Failure(BankTransferErrors.InvalidReceiptQuery);
        var search = query.SearchTerm?.Trim();
        if (search is { Length: > MaxSearchLength })
            return Result<BankTransferReceiptListResponse>.Failure(BankTransferErrors.InvalidReceiptQuery);
        var page = Math.Max(query.Page ?? 1, 1);
        var pageSize = Math.Clamp(query.PageSize ?? DefaultPageSize, 1, MaxPageSize);

        var result = await transfers.ListReceiptsAsync(
            new BankTransferReceiptFilter(Outcomes(view), string.IsNullOrEmpty(search) ? null : search, page, pageSize),
            cancellationToken);

        int Count(params BankTransferReceiptOutcome[] outcomes) =>
            outcomes.Sum(outcome => result.Counts.GetValueOrDefault(outcome));
        var counts = new BankTransferReceiptCountsResponse(
            result.Counts.Values.Sum(),
            Count(NeedsReviewOutcomes),
            Count(BankTransferReceiptOutcome.Matched),
            Count(BankTransferReceiptOutcome.Ignored));

        return Result<BankTransferReceiptListResponse>.Success(new BankTransferReceiptListResponse(
            result.Items.Select(ToResponse).ToList(), page,
            (int)Math.Ceiling((double)result.TotalItems / pageSize), pageSize, result.TotalItems, counts));
    }

    internal static IReadOnlyCollection<BankTransferReceiptOutcome>? Outcomes(BankTransferReceiptView view) =>
        view switch
        {
            BankTransferReceiptView.NeedsReview => NeedsReviewOutcomes,
            BankTransferReceiptView.Matched => [BankTransferReceiptOutcome.Matched],
            BankTransferReceiptView.Ignored => [BankTransferReceiptOutcome.Ignored],
            _ => null
        };

    private static BankTransferReceiptResponse ToResponse(BankTransferReceiptRow row)
    {
        var receipt = row.Receipt;
        var payment = row is
        {
            PaymentId: Guid paymentId, PaymentStatus: PaymentStatus status,
            ExpectedAmount: decimal expected, Plan: SubscriptionPlan plan, UserId: Guid userId
        }
            ? new BankTransferReceiptPaymentResponse(paymentId, status, expected, plan, userId,
                row.UserEmail ?? string.Empty, row.UserName)
            : null;
        return new BankTransferReceiptResponse(receipt.Id, receipt.Provider, receipt.ProviderTransactionId,
            receipt.Gateway, receipt.AccountNumber, receipt.TransferType, receipt.Amount, receipt.PaymentCode,
            receipt.Content, receipt.ReferenceCode, receipt.TransactionDate, receipt.Outcome, receipt.ReceivedAt,
            payment);
    }
}
