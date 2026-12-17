using Lumora.Core.Application.Features.Billing.Constants;
using Lumora.Core.Infrastructure.Persistence;
using System.Reflection;
using System.Text.Json;
using Lumora.Core.Api.Features.Audit.Controllers;
using Lumora.Core.Api.Features.Agents.Controllers;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Agents.Validators;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Audit.Services;
using Lumora.Core.Application.Features.Audit.Validators;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Audit.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class AuditLogTests
{
    [Fact]
    public async Task Merge_pages_filters_and_totals_are_tenant_scoped_and_sensitive_fields_are_withheld()
    {
        using var db = new AuditDb(new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var tenant = Guid.NewGuid();
        var user = new UserEntity { Email = "learner@example.test" };
        db.User.Add(user);
        var system = new AuditLogEntity(tenant, user.Id, "AgentPublished", "Agent", Guid.NewGuid(),
            AuditOutcome.Succeeded, null, null, "correlation-test", JsonDocument.Parse("""{"secret":"withhold"}"""));
        db.AuditLog.AddRange(system, new AuditLogEntity(Guid.NewGuid(), null, "OtherTenant", "Agent",
            null, AuditOutcome.Denied, null, null, null, null));
        var payment = new PaymentEntity(user.Id, SubscriptionPlan.OneMonth, 50m, "USD", "private-key", "hash", tenant);
        db.Payment.Add(payment);
        db.PaymentAuditLog.AddRange(
            new PaymentAuditLogEntity(payment.Id, user.Id, "private-key", PaymentAuditAction.Failed,
                PaymentStatus.Pending, PaymentStatus.Failed, "sensitive-provider-detail", "payment-correlation", tenant),
            new PaymentAuditLogEntity(payment.Id, user.Id, "legacy", PaymentAuditAction.Created,
                null, PaymentStatus.Pending, null, null),
            new PaymentAuditLogEntity(payment.Id, user.Id, "other", PaymentAuditAction.Created,
                null, PaymentStatus.Pending, null, null, Guid.NewGuid()));
        await db.SaveChangesAsync();
        var reader = new AuditLogReader(db);
        var first = await reader.ListAsync(tenant, new() { PageSize = 1 }, default);
        var second = await reader.ListAsync(tenant, new() { Page = 2, PageSize = 1 }, default);
        Assert.Equal(new AuditLogSummary(2, 1, 1, 1), first.Summary);
        Assert.Equal(2, first.TotalCount);
        Assert.Single(first.Items);
        Assert.Single(second.Items);
        Assert.NotEqual(first.Items[0].Id, second.Items[0].Id);
        Assert.All(first.Items.Concat(second.Items), item =>
        {
            Assert.Equal(tenant, item.TenantId);
            Assert.Null(item.Metadata);
            Assert.Null(item.Message);
            Assert.Null(item.IdempotencyKey);
            Assert.Equal(user.Email, item.ActorEmail);
        });
        var filtered = await reader.ListAsync(tenant, new() { Outcome = "Failed", Search = "LEARNER" }, default);
        Assert.Equal("payment", Assert.Single(filtered.Items).Source);
        Assert.Equal(1, filtered.Summary.Exceptions);
        var action = await reader.ListAsync(tenant, new() { Source = "system", Search = "published" }, default);
        Assert.Equal(system.Id, Assert.Single(action.Items).Id);
        var id = await reader.ListAsync(tenant, new() { Search = system.EntityId.ToString() }, default);
        Assert.Equal(system.Id, Assert.Single(id.Items).Id);
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1));
        Assert.Empty((await reader.ListAsync(tenant, new() { DateFrom = tomorrow }, default)).Items);
        Assert.Equal(2, (await reader.ListAsync(tenant, new() { DateTo = tomorrow }, default)).TotalCount);
        var clamped = await reader.ListAsync(tenant, new() { Page = 50, PageSize = 1 }, default);
        Assert.Equal(2, clamped.Page);
    }

    [Theory]
    [InlineData(0, 10, "all", "all")]
    [InlineData(1, 101, "all", "all")]
    [InlineData(1, 10, "invalid", "all")]
    [InlineData(1, 10, "all", "invalid")]
    public void Invalid_filters_are_rejected(int page, int pageSize, string source, string outcome) =>
        Assert.False(new AuditLogQueryValidator().Validate(new AuditLogQuery
        { Page = page, PageSize = pageSize, Source = source, Outcome = outcome }).IsValid);

    [Fact]
    public void Reversed_dates_and_unbounded_search_are_rejected()
    {
        var validator = new AuditLogQueryValidator();
        Assert.False(validator.Validate(new AuditLogQuery { DateFrom = new(2026, 10, 22), DateTo = new(2026, 10, 21) }).IsValid);
        Assert.False(validator.Validate(new AuditLogQuery { Search = new string('x', 201) }).IsValid);
    }

    [Fact]
    public async Task Membership_is_checked_before_reading_audit_records()
    {
        var reader = DispatchProxy.Create<IAuditLogReader, RejectCalls>();
        var membership = DispatchProxy.Create<ITenantMembershipService, InactiveMembership>();
        var result = await new AuditLogQueryService(reader, membership, new AuditLogQueryValidator())
            .ListAsync(Guid.NewGuid(), Guid.NewGuid(), new(), default);
        Assert.False(result.IsSuccess);
        Assert.Equal("TENANT_MEMBERSHIP_REQUIRED", result.Error!.Code);
    }

    [Fact]
    public void Endpoint_requires_audit_view_and_disables_http_caching()
    {
        var method = typeof(AuditLogsController).GetMethod(nameof(AuditLogsController.List))!;
        Assert.Equal(Permissions.Audit.View, method.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        Assert.True(method.GetCustomAttribute<Microsoft.AspNetCore.Mvc.ResponseCacheAttribute>()!.NoStore);
    }

    [Fact]
    public async Task Cost_report_also_requires_permission_membership_and_a_bounded_date_range()
    {
        var method = typeof(AiUsageController).GetMethod(nameof(AiUsageController.Get))!;
        Assert.Equal(Permissions.Audit.View, method.GetCustomAttribute<AuthorizeAttribute>()!.Policy);
        var reader = DispatchProxy.Create<IAiUsageReader, RejectCalls>();
        var membership = DispatchProxy.Create<ITenantMembershipService, InactiveMembership>();
        var validator = new AiUsageQueryValidator();
        var result = await new AiUsageQueryService(reader, membership, validator)
            .ReadAsync(Guid.NewGuid(), Guid.NewGuid(), new(), default);
        Assert.False(result.IsSuccess);
        Assert.False(validator.Validate(new AiUsageQuery
        { DateFrom = new(2020, 1, 1), DateTo = new(2026, 1, 1) }).IsValid);
        Assert.False(validator.Validate(new AiUsageQuery
        { DateFrom = new(2026, 10, 22), DateTo = new(2026, 10, 21) }).IsValid);
    }

    public class RejectCalls : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("Audit records must not be read before authorization.");
    }

    public class InactiveMembership : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Task.FromResult(false);
    }

    [Fact]
    public async Task Lumora_bank_transfer_messages_are_shown_and_provider_messages_withheld()
    {
        using var db = new AuditDb(new DbContextOptionsBuilder<CoreTestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var tenant = Guid.NewGuid();
        var user = new UserEntity { Email = "payer@example.test" };
        db.User.Add(user);
        var payment = new PaymentEntity(user.Id, SubscriptionPlan.OneMonth, 50m, "VND", "key", "hash", tenant);
        db.Payment.Add(payment);
        var messages = new[]
        {
            BankTransferAuditMessages.ReplacedByNewTransfer,
            BankTransferAuditMessages.CancelledByPayer,
            "Bank transfer 123 paid 10 of 50 VND; left pending for support.",
            "card_declined: provider detail"
        };
        foreach (var message in messages)
            db.PaymentAuditLog.Add(new PaymentAuditLogEntity(payment.Id, user.Id, "key", PaymentAuditAction.Failed,
                PaymentStatus.Pending, PaymentStatus.Failed, message, null, tenant));
        await db.SaveChangesAsync();

        var shown = (await new AuditLogReader(db).ListAsync(tenant, new() { PageSize = 10 }, default)).Items
            .Select(item => item.Message).ToHashSet();

        Assert.Contains(BankTransferAuditMessages.ReplacedByNewTransfer, shown);
        Assert.Contains(BankTransferAuditMessages.CancelledByPayer, shown);
        Assert.Contains("Bank transfer 123 paid 10 of 50 VND; left pending for support.", shown);
        Assert.DoesNotContain("card_declined: provider detail", shown);
        Assert.Contains(null, shown);
    }

    private sealed class AuditDb(DbContextOptions<CoreTestDbContext> options) : CoreTestDbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
            builder.Properties<JsonDocument>().HaveConversion<JsonConverter>();
    }

    private sealed class JsonConverter() : ValueConverter<JsonDocument, string>(
        value => value.RootElement.GetRawText(), value => JsonDocument.Parse(value, new JsonDocumentOptions()));
}
