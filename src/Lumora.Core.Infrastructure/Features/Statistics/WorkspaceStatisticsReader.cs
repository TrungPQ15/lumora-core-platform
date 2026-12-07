using Lumora.Core.Application.Features.Statistics;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Features.Statistics;

/// <summary>Aggregates in the database: only grouped rows (days, top agents, top people) leave PostgreSQL.</summary>
public sealed class WorkspaceStatisticsReader(CoreDbContext context) : IWorkspaceStatisticsReader
{
    public async Task<WorkspaceStatisticsResponse> ReadAsync(Guid tenantId, int days, int offsetMinutes,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var offset = TimeSpan.FromMinutes(offsetMinutes);
        var today = DateOnly.FromDateTime(nowUtc + offset);
        var from = today.AddDays(1 - days);
        var start = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue) - offset, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(today.AddDays(1).ToDateTime(TimeOnly.MinValue) - offset, DateTimeKind.Utc);
        var previousStart = start.AddDays(-days);

        var usage = context.AiUsageRecord.AsNoTracking()
            .Where(record => record.TenantId == tenantId && record.CreatedAt >= previousStart && record.CreatedAt < end);
        var current = usage.Where(record => record.CreatedAt >= start);

        var periods = await usage
            .GroupBy(record => record.CreatedAt >= start)
            .Select(group => new
            {
                IsCurrent = group.Key,
                Requests = group.Count(),
                Users = group.Select(record => record.UserId).Distinct().Count(),
                Cost = group.Sum(record => record.EstimatedCostUsd ?? 0m),
                Tokens = group.Sum(record => (record.InputTokenCount ?? 0) + (record.OutputTokenCount ?? 0))
            })
            .ToListAsync(cancellationToken);

        var members = context.TenantUser.AsNoTracking().Where(member => member.TenantId == tenantId);
        var newMembersCurrent = await members.CountAsync(member => member.CreatedAt >= start && member.CreatedAt < end,
            cancellationToken);
        var newMembersPrevious = await members.CountAsync(
            member => member.CreatedAt >= previousStart && member.CreatedAt < start, cancellationToken);

        StatisticsTotals Totals(bool isCurrent, int newMembers)
        {
            var row = periods.SingleOrDefault(item => item.IsCurrent == isCurrent);
            return row is null
                ? new(0, 0, 0m, 0, newMembers)
                : new(row.Requests, row.Users, decimal.Round(row.Cost, 4), row.Tokens, newMembers);
        }

        // Days in the caller's time zone: shift each timestamp by the offset, then take its date.
        var dailyRows = await current
            .GroupBy(record => record.CreatedAt.AddMinutes(offsetMinutes).Date)
            .Select(group => new
            {
                Day = group.Key,
                Requests = group.Count(),
                Users = group.Select(record => record.UserId).Distinct().Count(),
                Cost = group.Sum(record => record.EstimatedCostUsd ?? 0m)
            })
            .ToListAsync(cancellationToken);
        var byDay = dailyRows.ToDictionary(row => DateOnly.FromDateTime(row.Day));
        var daily = Enumerable.Range(0, days).Select(index => from.AddDays(index)).Select(day =>
            byDay.TryGetValue(day, out var row)
                ? new StatisticsDay(day, row.Requests, row.Users, decimal.Round(row.Cost, 4))
                : new StatisticsDay(day, 0, 0, 0m)).ToArray();

        var agentRows = await current
            .GroupBy(record => record.AgentId)
            .Select(group => new
            {
                Id = group.Key,
                Requests = group.Count(),
                Cost = group.Sum(record => record.EstimatedCostUsd ?? 0m)
            })
            .OrderByDescending(row => row.Requests).ThenByDescending(row => row.Cost)
            .Take(WorkspaceStatisticsService.TopCount)
            .ToListAsync(cancellationToken);
        var agentIds = agentRows.Select(row => row.Id).ToArray();
        var agentNames = await context.Agent.AsNoTracking().IgnoreQueryFilters()
            .Where(agent => agentIds.Contains(agent.Id) && agent.TenantId == tenantId)
            .ToDictionaryAsync(agent => agent.Id, agent => agent.Name, cancellationToken);

        var personRows = await current
            .GroupBy(record => record.UserId)
            .Select(group => new
            {
                Id = group.Key,
                Requests = group.Count(),
                Cost = group.Sum(record => record.EstimatedCostUsd ?? 0m)
            })
            .OrderByDescending(row => row.Requests).ThenByDescending(row => row.Cost)
            .Take(WorkspaceStatisticsService.TopCount)
            .ToListAsync(cancellationToken);
        var personIds = personRows.Select(row => row.Id).ToArray();
        var people = await context.User.AsNoTracking().IgnoreQueryFilters()
            .Where(user => personIds.Contains(user.Id))
            .Select(user => new { user.Id, user.FirstName, user.LastName, user.Email })
            .ToDictionaryAsync(user => user.Id, cancellationToken);

        var activeMembers = members.Where(member => member.Status == TenantUserStatus.Active);
        var activeCount = await activeMembers.CountAsync(cancellationToken);
        var paid = await context.Subscription.AsNoTracking()
            .Where(subscription => subscription.TenantId == tenantId && subscription.ExpiresAt > nowUtc &&
                subscription.Tier != SubscriptionTier.Free &&
                activeMembers.Any(member => member.UserId == subscription.UserId))
            .GroupBy(subscription => subscription.Tier)
            .Select(group => new { Tier = group.Key, Count = group.Select(item => item.UserId).Distinct().Count() })
            .ToListAsync(cancellationToken);
        int Paid(SubscriptionTier tier) => paid.SingleOrDefault(row => row.Tier == tier)?.Count ?? 0;
        var paidTotal = paid.Sum(row => row.Count);

        var tickets = context.Set<SupportTicketEntity>().AsNoTracking().Where(ticket => ticket.TenantId == tenantId);
        var startOffset = new DateTimeOffset(start, TimeSpan.Zero);
        var endOffset = new DateTimeOffset(end, TimeSpan.Zero);
        var support = new StatisticsSupport(
            await tickets.CountAsync(ticket => ticket.Status != SupportTicketStatus.Closed, cancellationToken),
            await tickets.CountAsync(ticket => ticket.CreatedAt >= startOffset && ticket.CreatedAt < endOffset,
                cancellationToken),
            await tickets.CountAsync(ticket => ticket.ClosedAt >= startOffset && ticket.ClosedAt < endOffset,
                cancellationToken));

        return new WorkspaceStatisticsResponse(
            days, from, today,
            Totals(true, newMembersCurrent),
            Totals(false, newMembersPrevious),
            daily,
            agentRows.Select(row => new StatisticsAgent(row.Id, agentNames.GetValueOrDefault(row.Id), row.Requests,
                decimal.Round(row.Cost, 4))).ToArray(),
            personRows.Select(row => people.TryGetValue(row.Id, out var person)
                ? new StatisticsPerson(row.Id, FullName(person.FirstName, person.LastName), person.Email, row.Requests,
                    decimal.Round(row.Cost, 4))
                : new StatisticsPerson(row.Id, null, null, row.Requests, decimal.Round(row.Cost, 4))).ToArray(),
            new StatisticsMembers(activeCount, Math.Max(0, activeCount - paidTotal), Paid(SubscriptionTier.Pro),
                Paid(SubscriptionTier.Max), Paid(SubscriptionTier.Ultra)),
            support);
    }

    private static string? FullName(string? first, string? last)
    {
        var name = $"{first} {last}".Trim();
        return name.Length == 0 ? null : name;
    }
}
