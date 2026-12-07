using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Tenants.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;

namespace Lumora.Core.Application.Features.Statistics;

/// <summary>
/// The workspace's activity over a period, beside the same figures for the period before it (2026-12-07). Model use
/// comes from <c>AiUsageRecords</c> (every reply, voice turn, evaluation and product feature that called a model);
/// people and plans from the workspace's members; support from its requests.
/// </summary>
public sealed record WorkspaceStatisticsResponse(
    int Days,
    DateOnly From,
    DateOnly To,
    StatisticsTotals Current,
    StatisticsTotals Previous,
    IReadOnlyList<StatisticsDay> Daily,
    IReadOnlyList<StatisticsAgent> TopAgents,
    IReadOnlyList<StatisticsPerson> TopPeople,
    StatisticsMembers Members,
    StatisticsSupport Support);

/// <summary>Model calls, distinct people who used AI, estimated model cost, tokens and members who joined.</summary>
public sealed record StatisticsTotals(int AiRequests, int ActiveUsers, decimal CostUsd, long Tokens, int NewMembers);

/// <summary>One day in the caller's time zone; days without use are present with zeros.</summary>
public sealed record StatisticsDay(DateOnly Date, int AiRequests, int ActiveUsers, decimal CostUsd);

public sealed record StatisticsAgent(Guid AgentId, string? Name, int AiRequests, decimal CostUsd);

public sealed record StatisticsPerson(Guid UserId, string? Name, string? Email, int AiRequests, decimal CostUsd);

/// <summary>Active members now, and how many hold a paid plan that has not ended, per tier.</summary>
public sealed record StatisticsMembers(int Active, int Free, int Pro, int Max, int Ultra);

/// <summary>Requests waiting now (open or answered), and requests opened and closed in the period.</summary>
public sealed record StatisticsSupport(int Waiting, int Opened, int Closed);

public interface IWorkspaceStatisticsReader
{
    /// <param name="offsetMinutes">The caller's UTC offset, so days start at the caller's midnight.</param>
    Task<WorkspaceStatisticsResponse> ReadAsync(Guid tenantId, int days, int offsetMinutes, DateTime nowUtc,
        CancellationToken cancellationToken);
}

public interface IWorkspaceStatisticsService
{
    Task<Result<WorkspaceStatisticsResponse>> GetAsync(Guid tenantId, Guid userId, int days, int offsetMinutes,
        CancellationToken cancellationToken);
}

public sealed class WorkspaceStatisticsService(
    IWorkspaceStatisticsReader reader, ITenantMembershipService membership, TimeProvider time)
    : IWorkspaceStatisticsService
{
    /// <summary>The periods the page offers.</summary>
    public static readonly IReadOnlySet<int> AllowedDays = new HashSet<int> { 7, 30, 90 };
    public const int MaxOffsetMinutes = 14 * 60;
    public const int TopCount = 5;

    public static readonly AppError InvalidPeriod = new("STATISTICS_INVALID_PERIOD",
        "Choose a period of 7, 30 or 90 days.", ErrorType.Validation);

    public async Task<Result<WorkspaceStatisticsResponse>> GetAsync(Guid tenantId, Guid userId, int days,
        int offsetMinutes, CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty || userId == Guid.Empty ||
            !await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<WorkspaceStatisticsResponse>.Failure(TenantErrors.MembershipRequired);
        if (!AllowedDays.Contains(days) || Math.Abs(offsetMinutes) > MaxOffsetMinutes)
            return Result<WorkspaceStatisticsResponse>.Failure(InvalidPeriod);
        return Result<WorkspaceStatisticsResponse>.Success(
            await reader.ReadAsync(tenantId, days, offsetMinutes, time.GetUtcNow().UtcDateTime, cancellationToken));
    }
}
