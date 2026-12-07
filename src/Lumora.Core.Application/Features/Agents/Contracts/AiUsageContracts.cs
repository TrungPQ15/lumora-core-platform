namespace Lumora.Core.Application.Features.Agents.Contracts;

/// <summary>Inclusive UTC dates for a bounded completed-turn usage report.</summary>
public sealed record AiUsageQuery
{
    public DateOnly DateFrom { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30);
    public DateOnly DateTo { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow);
}

/// <summary>Known token and estimated USD cost subtotals, with unknown costs counted separately.</summary>
public sealed record AiModelUsageResponse(
    Guid ModelDeploymentId, int Records, long KnownInputTokens, long KnownOutputTokens,
    decimal EstimatedKnownCostUsd, int UnpricedRecords, int UsageUnavailableRecords);

/// <summary>Tenant-scoped completed-turn estimates, not an invoice or a spending limit.</summary>
public sealed record AiUsageResponse(
    DateOnly DateFrom, DateOnly DateTo, IReadOnlyList<AiModelUsageResponse> Models);
