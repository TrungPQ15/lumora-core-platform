using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class BankTransferRepository(CoreDbContext context) : IBankTransferRepository
{
    private DbSet<PaymentEntity> Payments => context.Set<PaymentEntity>();
    private DbSet<BankTransferReceiptEntity> Receipts => context.Set<BankTransferReceiptEntity>();

    public Task<bool> PaymentCodeExistsAsync(string paymentCode, CancellationToken cancellationToken) =>
        Payments.AnyAsync(payment => payment.PaymentCode == paymentCode, cancellationToken);

    public Task<PaymentEntity?> GetByPaymentCodeAsync(string paymentCode, CancellationToken cancellationToken) =>
        Payments.AsTracking().SingleOrDefaultAsync(payment => payment.PaymentCode == paymentCode, cancellationToken);

    public async Task<IReadOnlyList<PaymentEntity>> ListPendingTransfersAsync(Guid userId,
        CancellationToken cancellationToken) =>
        await Payments.AsTracking()
            .Where(payment => payment.UserId == userId && payment.Method == PaymentMethod.BankTransfer &&
                payment.Status == PaymentStatus.Pending)
            .ToListAsync(cancellationToken);

    public Task<bool> ReceiptExistsAsync(string provider, string providerTransactionId,
        CancellationToken cancellationToken) =>
        Receipts.AnyAsync(receipt => receipt.Provider == provider &&
            receipt.ProviderTransactionId == providerTransactionId, cancellationToken);

    public async Task AddReceiptAsync(BankTransferReceiptEntity receipt, CancellationToken cancellationToken) =>
        await Receipts.AddAsync(receipt, cancellationToken);

    public async Task<BankTransferReceiptPage> ListReceiptsAsync(BankTransferReceiptFilter filter,
        CancellationToken cancellationToken)
    {
        var rows =
            from receipt in Receipts
            join payment in Payments on receipt.PaymentId equals (Guid?)payment.Id into matched
            from payment in matched.DefaultIfEmpty()
            select new
            {
                Receipt = receipt,
                PaymentId = (Guid?)payment.Id,
                PaymentStatus = (PaymentStatus?)payment.Status,
                ExpectedAmount = (decimal?)payment.Amount,
                Plan = (SubscriptionPlan?)payment.Plan,
                UserId = (Guid?)payment.UserId,
                UserEmail = payment.User.Email,
                FirstName = payment.User.FirstName,
                LastName = payment.User.LastName
            };

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim().ToUpperInvariant();
            rows = rows.Where(row =>
                (row.Receipt.PaymentCode != null && row.Receipt.PaymentCode.Contains(term)) ||
                row.Receipt.Content.ToUpper().Contains(term) ||
                (row.Receipt.ReferenceCode != null && row.Receipt.ReferenceCode.ToUpper().Contains(term)) ||
                (row.UserEmail != null && row.UserEmail.ToUpper().Contains(term)));
        }

        var counts = await rows.GroupBy(row => row.Receipt.Outcome)
            .Select(group => new { Outcome = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Outcome, group => group.Count, cancellationToken);

        if (filter.Outcomes is { Count: > 0 } outcomes)
            rows = rows.Where(row => outcomes.Contains(row.Receipt.Outcome));

        var total = await rows.CountAsync(cancellationToken);
        var page = await rows.OrderByDescending(row => row.Receipt.ReceivedAt)
            .ThenByDescending(row => row.Receipt.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return new BankTransferReceiptPage(
            page.Select(row => new BankTransferReceiptRow(row.Receipt, row.PaymentId, row.PaymentStatus,
                row.ExpectedAmount, row.Plan, row.UserId, row.UserEmail,
                string.Join(' ', new[] { row.FirstName, row.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)))
                    is { Length: > 0 } name ? name : null)).ToList(),
            total, counts);
    }
}
