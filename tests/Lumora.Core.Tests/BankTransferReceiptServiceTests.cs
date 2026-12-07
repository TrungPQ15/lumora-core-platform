using System.Reflection;
using Lumora.Core.Application.Features.Billing.Contracts;
using Lumora.Core.Application.Features.Billing.Services;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class BankTransferReceiptServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 17, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Lists_newest_first_with_the_matched_payment_and_its_payer()
    {
        using var db = InMemoryAppDb.Create();
        var payment = await SeedAsync(db);

        var result = await Service(db).ListAsync(new(), default);

        Assert.True(result.IsSuccess);
        var list = result.Value!;
        Assert.Equal(5, list.TotalItems);
        Assert.Equal(["rx-5", "rx-4", "rx-3", "rx-2", "rx-1"], list.Data.Select(row => row.ProviderTransactionId));
        var underpaid = list.Data.Single(row => row.Outcome == BankTransferReceiptOutcome.Underpaid);
        Assert.NotNull(underpaid.Payment);
        Assert.Equal(payment.Id, underpaid.Payment!.PaymentId);
        Assert.Equal(1_300_000m, underpaid.Payment.ExpectedAmount);
        Assert.Equal("payer@example.test", underpaid.Payment.Email);
        Assert.Equal("Lan Tran", underpaid.Payment.Name);
        Assert.Null(list.Data.Single(row => row.Outcome == BankTransferReceiptOutcome.Unmatched).Payment);
        Assert.Equal(new BankTransferReceiptCountsResponse(5, 3, 1, 1), list.Counts);
    }

    [Fact]
    public async Task Needs_review_holds_money_that_activated_nothing()
    {
        using var db = InMemoryAppDb.Create();
        await SeedAsync(db);

        var result = await Service(db).ListAsync(new() { View = BankTransferReceiptView.NeedsReview }, default);

        Assert.Equal(
            [BankTransferReceiptOutcome.AlreadyPaid, BankTransferReceiptOutcome.Unmatched, BankTransferReceiptOutcome.Underpaid],
            result.Value!.Data.Select(row => row.Outcome));
        Assert.Equal(3, result.Value.TotalItems);
        Assert.Equal(5, result.Value.Counts.All); // counts stay per view so the tabs keep their numbers
    }

    [Fact]
    public async Task Search_matches_code_memo_reference_and_payer_email_and_narrows_the_counts()
    {
        using var db = InMemoryAppDb.Create();
        await SeedAsync(db);
        var service = Service(db);

        var byEmail = await service.ListAsync(new() { SearchTerm = "PAYER@" }, default);
        var byMemo = await service.ListAsync(new() { SearchTerm = "tien nha" }, default);
        var byReference = await service.ListAsync(new() { SearchTerm = "ft2611" }, default);

        Assert.Equal(3, byEmail.Value!.TotalItems); // the payment's three receipts
        Assert.Equal(new BankTransferReceiptCountsResponse(3, 2, 1, 0), byEmail.Value.Counts);
        Assert.Equal("rx-3", Assert.Single(byMemo.Value!.Data).ProviderTransactionId);
        Assert.Equal("rx-1", Assert.Single(byReference.Value!.Data).ProviderTransactionId);
    }

    [Fact]
    public async Task Pages_and_clamps_the_page_size()
    {
        using var db = InMemoryAppDb.Create();
        await SeedAsync(db);
        var service = Service(db);

        var second = await service.ListAsync(new() { Page = 2, PageSize = 2 }, default);
        var huge = await service.ListAsync(new() { PageSize = 10_000 }, default);

        Assert.Equal(["rx-3", "rx-2"], second.Value!.Data.Select(row => row.ProviderTransactionId));
        Assert.Equal(3, second.Value.TotalPages);
        Assert.Equal(BankTransferReceiptService.MaxPageSize, huge.Value!.PageSize);
    }

    [Fact]
    public async Task Refuses_people_outside_an_active_membership_and_overlong_searches()
    {
        using var db = InMemoryAppDb.Create();

        var outsider = await Service(db, member: false).ListAsync(new(), default);
        var overlong = await Service(db).ListAsync(new() { SearchTerm = new string('x', 101) }, default);

        Assert.False(outsider.IsSuccess);
        Assert.False(overlong.IsSuccess);
    }

    private static BankTransferReceiptService Service(CoreTestDbContext db, bool member = true)
    {
        var userId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        return new(new BankTransferRepository(db),
            Stub<ITenantMembershipService>((_, _) => Task.FromResult(member)),
            Stub<ICurrentUser>((method, _) => method.Name switch
            {
                "get_IsAuthenticated" => true,
                "get_UserId" => userId,
                "get_TenantId" => tenantId,
                _ => null
            }));
    }

    private static async Task<PaymentEntity> SeedAsync(CoreTestDbContext db)
    {
        var user = new UserEntity { Email = "payer@example.test", FirstName = "Lan", LastName = "Tran" };
        var payment = PaymentEntity.ForBankTransfer(user.Id, Guid.NewGuid(), SubscriptionPlan.OneMonth,
            1_300_000m, "VND", "key", "hash", "LMRABCDEFGH", DateTime.UtcNow.AddMinutes(30), null);
        db.Add(user);
        db.Add(payment);
        db.AddRange(
            Receipt("rx-1", BankTransferReceiptOutcome.Underpaid, 1_000_000m, "LMRABCDEFGH", payment.Id, reference: "FT26110001"),
            Receipt("rx-2", BankTransferReceiptOutcome.Matched, 1_300_000m, "LMRABCDEFGH", payment.Id),
            Receipt("rx-3", BankTransferReceiptOutcome.Unmatched, 500_000m, null, null, content: "Chuyen tien nha"),
            Receipt("rx-4", BankTransferReceiptOutcome.Ignored, 200_000m, null, null),
            Receipt("rx-5", BankTransferReceiptOutcome.AlreadyPaid, 1_300_000m, "LMRABCDEFGH", payment.Id));
        await db.SaveChangesAsync();
        return payment;
    }

    private static BankTransferReceiptEntity Receipt(string id, BankTransferReceiptOutcome outcome, decimal amount,
        string? code, Guid? paymentId, string? content = null, string? reference = null) => new()
        {
            Provider = "SePay",
            ProviderTransactionId = id,
            Gateway = "Vietcombank",
            AccountNumber = "0123456789",
            TransferType = outcome == BankTransferReceiptOutcome.Ignored ? "out" : "in",
            Amount = amount,
            PaymentCode = code,
            Content = content ?? code ?? "no code",
            ReferenceCode = reference,
            Outcome = outcome,
            PaymentId = paymentId,
            ReceivedAt = Start.AddMinutes(int.Parse(id[3..]))
        };

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, BankTransferServiceTests.Handler>();
        ((BankTransferServiceTests.Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }
}
