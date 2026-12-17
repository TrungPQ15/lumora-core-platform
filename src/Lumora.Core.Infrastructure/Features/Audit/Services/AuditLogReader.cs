using Lumora.Core.Application.Features.Billing.Constants;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Audit.Services;

public sealed class AuditLogReader(CoreDbContext context) : IAuditLogReader
{
    public async Task<AuditLogPageResponse> ListAsync(
        Guid tenantId, AuditLogQuery query, CancellationToken cancellationToken)
    {
        var system = context.AuditLog.AsNoTracking().Where(x => x.TenantId == tenantId);
        var payment = context.PaymentAuditLog.AsNoTracking().Where(x => x.TenantId == tenantId);
        if (query.Source == "payment") system = system.Where(x => false);
        if (query.Source == "system") payment = payment.Where(x => false);
        if (query.DateFrom is { } from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            system = system.Where(x => x.CreatedAt >= start);
            payment = payment.Where(x => x.CreatedAt >= start);
        }
        if (query.DateTo is { } to)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            system = system.Where(x => x.CreatedAt < end);
            payment = payment.Where(x => x.CreatedAt < end);
        }
        if (query.Outcome != "all")
        {
            system = Enum.TryParse<AuditOutcome>(query.Outcome, out var outcome)
                ? system.Where(x => x.Outcome == outcome) : system.Where(x => false);
            payment = Enum.TryParse<PaymentStatus>(query.Outcome, out var status)
                ? payment.Where(x => x.ToStatus == status) : payment.Where(x => false);
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLowerInvariant();
            var isId = Guid.TryParse(search, out var id);
            // Audit entries keep user ids as plain values (no foreign key: the user may have been deleted since).
            var users = context.User.AsNoTracking().IgnoreQueryFilters();
            system = system.Where(x =>
                x.Action.ToLower().Contains(search) || x.EntityType.ToLower().Contains(search) ||
                (x.CorrelationId != null && x.CorrelationId.ToLower().Contains(search)) ||
                users.Any(user => user.Id == x.UserId && (user.Email.ToLower().Contains(search) ||
                    (user.FullName != null && user.FullName.ToLower().Contains(search)))) ||
                (isId && (x.Id == id || x.UserId == id || x.EntityId == id)));
            var hasAction = Enum.TryParse<PaymentAuditAction>(query.Search.Trim(), true, out var action);
            payment = payment.Where(x =>
                (x.CorrelationId != null && x.CorrelationId.ToLower().Contains(search)) ||
                users.Any(user => user.Id == x.UserId && (user.Email.ToLower().Contains(search) ||
                    (user.FullName != null && user.FullName.ToLower().Contains(search)))) ||
                (isId && (x.Id == id || x.PaymentId == id || x.UserId == id)) ||
                (hasAction && x.Action == action));
        }

        var systemCount = await system.CountAsync(cancellationToken);
        var paymentCount = await payment.CountAsync(cancellationToken);
        var exceptions = await system.CountAsync(
            x => x.Outcome == AuditOutcome.Failed || x.Outcome == AuditOutcome.Denied, cancellationToken);
        exceptions += await payment.CountAsync(
            x => x.ToStatus == PaymentStatus.Failed || x.Action == PaymentAuditAction.IdempotencyConflict,
            cancellationToken);
        var total = systemCount + paymentCount;
        var page = Math.Min(query.Page, Math.Max(1, (int)Math.Ceiling(total / (double)query.PageSize)));

        // Merge only keys in SQL; materialize details for this bounded page, not the entire audit trail.
        var keys = await system.Select(x => new { x.Id, x.CreatedAt, IsPayment = false })
            .Concat(payment.Select(x => new { x.Id, x.CreatedAt, IsPayment = true }))
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).ThenBy(x => x.IsPayment)
            .Skip((page - 1) * query.PageSize).Take(query.PageSize).ToArrayAsync(cancellationToken);
        var systemIds = keys.Where(x => !x.IsPayment).Select(x => x.Id).ToArray();
        var paymentIds = keys.Where(x => x.IsPayment).Select(x => x.Id).ToArray();
        var systemRecords = await system.Where(x => systemIds.Contains(x.Id)).ToArrayAsync(cancellationToken);
        var paymentRecords = await payment.Where(x => paymentIds.Contains(x.Id)).ToArrayAsync(cancellationToken);
        var userIds = systemRecords.Select(x => x.UserId).Concat(paymentRecords.Select(x => (Guid?)x.UserId))
            .OfType<Guid>().Distinct().ToArray();
        var people = await context.User.AsNoTracking().IgnoreQueryFilters().Where(user => userIds.Contains(user.Id))
            .Select(user => new { user.Id, user.FullName, user.Email }).ToDictionaryAsync(user => user.Id, cancellationToken);
        (string? Name, string? Email) Person(Guid? userId) =>
            userId is { } key && people.TryGetValue(key, out var person) ? (person.FullName, person.Email) : (null, null);
        var records = systemRecords.Select(x => Map(x, Person(x.UserId)))
            .Concat(paymentRecords.Select(x => Map(x, Person(x.UserId)))).ToArray();
        var items = keys.Select(key => records.Single(x =>
            x.Id == key.Id && x.CreatedAt.UtcDateTime == key.CreatedAt &&
            (x.Source == "payment") == key.IsPayment)).ToArray();
        return new(items, page, query.PageSize, total, new(total, systemCount, paymentCount, exceptions));
    }

    // A deleted user's entries keep the id with no name or email.
    private static AuditLogResponse Map(AuditLogEntity x, (string? Name, string? Email) person) => new(
        x.Id, "system", new(DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc)), x.TenantId, x.UserId,
        person.Name, person.Email, x.Action, x.CorrelationId, x.EntityType, x.EntityId,
        x.Outcome.ToString(), x.IpAddress, x.UserAgent, null, null, null, null, null, null, EntityName(x.Metadata));

    // Only the "name" text of the metadata leaves the server; everything else in it stays withheld.
    public static string? EntityName(System.Text.Json.JsonDocument? metadata)
    {
        if (metadata?.RootElement is not { ValueKind: System.Text.Json.JsonValueKind.Object } root ||
            !root.TryGetProperty("name", out var name) || name.ValueKind != System.Text.Json.JsonValueKind.String)
            return null;
        var text = name.GetString()?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= AuditLogResponse.MaxEntityNameLength ? text : text[..AuditLogResponse.MaxEntityNameLength];
    }

    // The idempotency key and a provider's message stay withheld; the bank-transfer messages Lumora writes are shown.
    private static AuditLogResponse Map(PaymentAuditLogEntity x, (string? Name, string? Email) person) => new(
        x.Id, "payment", new(DateTime.SpecifyKind(x.CreatedAt, DateTimeKind.Utc)), x.TenantId!.Value, x.UserId,
        person.Name, person.Email, x.Action.ToString(), x.CorrelationId, null, null,
        null, null, null, null, x.PaymentId, null, x.FromStatus?.ToString(), x.ToStatus?.ToString(),
        BankTransferAuditMessages.IsShown(x.Message) ? x.Message : null);
}
