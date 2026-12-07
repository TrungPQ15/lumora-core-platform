using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using Lumora.Core.Application.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class SubscriptionPricingTests
{
    [Theory]
    [InlineData(SubscriptionPlan.OneMonth, 50, 1)]
    [InlineData(SubscriptionPlan.SixMonths, 300, 6)]
    [InlineData(SubscriptionPlan.OneYear, 600, 12)]
    public async Task New_purchase_uses_authoritative_price_and_tenant_audit(
        SubscriptionPlan plan, int amount, int months)
    {
        var fixture = new Fixture();
        var result = await fixture.Service.StartUpgradeAsync(fixture.UserId, fixture.TenantId,
            new() { Plan = plan }, "key", "test-correlation", default);
        Assert.True(result.IsSuccess);
        Assert.Equal(amount, result.Value!.Amount);
        Assert.Equal(months, SubscriptionPlans.GetDurationInMonths(plan));
        Assert.Equal(fixture.TenantId, Assert.Single(fixture.Payments).TenantId);
        Assert.Equal(fixture.TenantId, Assert.Single(fixture.Audits).TenantId);
        Assert.Equal("test-correlation", fixture.Audits[0].CorrelationId);
        Assert.Equal(PaymentStatus.Pending, result.Value.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retry_preserves_original_price_and_does_not_charge_again_after_price_change(bool legacy)
    {
        var fixture = new Fixture();
        var original = new PaymentEntity(fixture.UserId, SubscriptionPlan.OneMonth, 9.99m,
            "USD", "key", "original-price-hash", legacy ? null : fixture.TenantId);
        fixture.Payments.Add(original);
        var result = await fixture.Service.StartUpgradeAsync(fixture.UserId, fixture.TenantId,
            new() { Plan = SubscriptionPlan.OneMonth }, "key", null, default);
        Assert.True(result.IsSuccess);
        Assert.Equal(original.Id, result.Value!.PaymentId);
        Assert.Equal(9.99m, result.Value.Amount);
        Assert.Single(fixture.Payments);
        Assert.Equal(original.TenantId, Assert.Single(fixture.Audits).TenantId);
        Assert.Equal(PaymentAuditAction.IdempotencyReplay, fixture.Audits[0].Action);
    }

    [Fact]
    public async Task Reusing_key_for_different_plan_records_conflict_without_creating_payment()
    {
        var fixture = new Fixture();
        fixture.Payments.Add(new(fixture.UserId, SubscriptionPlan.OneMonth, 50m,
            "USD", "key", "hash", fixture.TenantId));
        var result = await fixture.Service.StartUpgradeAsync(fixture.UserId, fixture.TenantId,
            new() { Plan = SubscriptionPlan.OneYear }, "key", null, default);
        Assert.False(result.IsSuccess);
        Assert.Single(fixture.Payments);
        Assert.Equal(PaymentAuditAction.IdempotencyConflict, Assert.Single(fixture.Audits).Action);
    }

    [Fact]
    public async Task Nonmember_cannot_create_a_payment_or_audit()
    {
        var fixture = new Fixture { IsMember = false };
        var result = await fixture.Service.StartUpgradeAsync(fixture.UserId, fixture.TenantId,
            new() { Plan = SubscriptionPlan.OneMonth }, "key", null, default);
        Assert.False(result.IsSuccess);
        Assert.Empty(fixture.Payments);
        Assert.Empty(fixture.Audits);
    }

    [Fact]
    public async Task Completion_does_not_access_another_tenants_payment()
    {
        var fixture = new Fixture();
        var payment = new PaymentEntity(fixture.UserId, SubscriptionPlan.OneMonth, 50m,
            "USD", "key", "hash", Guid.NewGuid());
        fixture.Payments.Add(payment);
        var result = await fixture.Service.CompletePaymentAsync(fixture.UserId, fixture.TenantId,
            payment.Id, new() { Succeed = true }, null, default);
        Assert.False(result.IsSuccess);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Empty(fixture.Audits);
    }

    private sealed class Fixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid TenantId { get; } = Guid.NewGuid();
        public bool IsMember { get; init; } = true;
        public List<PaymentEntity> Payments { get; } = [];
        public List<PaymentAuditLogEntity> Audits { get; } = [];
        public SubscriptionService Service { get; }

        public Fixture()
        {
            Service = new(
                Stub<IUserRepository>((_, _) => Task.FromResult<UserEntity?>(new() { Id = UserId })),
                Stub<ISubscriptionRepository>((_, _) => throw new InvalidOperationException("No subscription should be changed.")),
                Stub<IPaymentRepository>((method, args) => method.Name switch
                {
                    "GetByIdempotencyKeyAsync" => Task.FromResult(Payments.FirstOrDefault(x =>
                        x.UserId == (Guid)args![0]! && (x.TenantId == (Guid)args[1]! || x.TenantId == null) &&
                        x.IdempotencyKey == (string)args[2]!)),
                    "GetByIdForUserAsync" => Task.FromResult(Payments.FirstOrDefault(x =>
                        x.Id == (Guid)args![0]! && x.UserId == (Guid)args[1]!)),
                    "AddAsync" => AddPayment((PaymentEntity)args![0]!),
                    _ => throw new NotSupportedException(method.Name)
                }),
                Stub<IPaymentAuditLogRepository>((_, args) => AddAudit((PaymentAuditLogEntity)args![0]!)),
                Stub<IUnitOfWork>((_, _) => Task.FromResult(1)),
                Stub<ITenantMembershipService>((_, _) => Task.FromResult(IsMember)));
        }

        private Task AddPayment(PaymentEntity payment) { Payments.Add(payment); return Task.CompletedTask; }
        private Task AddAudit(PaymentAuditLogEntity audit) { Audits.Add(audit); return Task.CompletedTask; }
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Handler>();
        ((Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    public class Handler : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> InvokeHandler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeHandler(method!, args);
    }
}
