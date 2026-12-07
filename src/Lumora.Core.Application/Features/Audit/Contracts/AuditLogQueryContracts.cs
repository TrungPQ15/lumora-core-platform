using System.Text.Json;

namespace Lumora.Core.Application.Features.Audit.Contracts;

/// <summary>Filters a tenant's audit trail. Dates are inclusive UTC calendar dates.</summary>
public sealed record AuditLogQuery
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 10;
    public string? Search { get; init; }
    public string Source { get; init; } = "all";
    public string Outcome { get; init; } = "all";
    public DateOnly? DateFrom { get; init; }
    public DateOnly? DateTo { get; init; }
}

/// <summary>
/// A bounded audit record; unstructured metadata and payment messages are withheld. <see cref="EntityName"/> is the
/// one exception: the metadata's <c>name</c> text, cut to <see cref="MaxEntityNameLength"/>, so the list can say which
/// department or pack changed (2026-12-07).
/// </summary>
public sealed record AuditLogResponse(
    Guid Id, string Source, DateTimeOffset CreatedAt, Guid TenantId, Guid? UserId,
    string? ActorName, string? ActorEmail, string Action, string? CorrelationId,
    string? EntityType, Guid? EntityId, string? Outcome, string? IpAddress,
    string? UserAgent, JsonElement? Metadata, Guid? PaymentId, string? IdempotencyKey,
    string? FromStatus, string? ToStatus, string? Message, string? EntityName = null)
{
    public const int MaxEntityNameLength = 120;
}

/// <summary>Counts matching the same filters as the audit page.</summary>
public sealed record AuditLogSummary(int Total, int System, int Payment, int Exceptions);

/// <summary>A server-paged audit trail with filtered totals.</summary>
public sealed record AuditLogPageResponse(
    IReadOnlyList<AuditLogResponse> Items, int Page, int PageSize, int TotalCount,
    AuditLogSummary Summary);
