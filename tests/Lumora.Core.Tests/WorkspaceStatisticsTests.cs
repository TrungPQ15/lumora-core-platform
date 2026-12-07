using Lumora.Core.Application.Features.Statistics;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Features.Statistics;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>2026-12-07: the Statistics page's figures for one workspace and period, in the caller's time zone.</summary>
public sealed class WorkspaceStatisticsTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 3, 0, 0, DateTimeKind.Utc); // 10:00 in Vietnam

    [Fact]
    public async Task Seven_days_add_up_by_local_day_agent_and_person_and_compare_with_the_week_before()
    {
        using var db = InMemoryAppDb.Create();
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        var lan = new UserEntity { Email = "lan@bikerental.example", FirstName = "Lan", LastName = "Rider" };
        var minh = new UserEntity { Email = "minh@bikerental.example", FirstName = "Minh", LastName = null };
        db.AddRange(lan, minh);
        var repairs = new AgentEntity { TenantId = tenant, Name = "Repairs helper" };
        var rentals = new AgentEntity { TenantId = tenant, Name = "Rental desk" };
        db.AddRange(repairs, rentals);
        db.AddRange(
            new TenantUserEntity { TenantId = tenant, UserId = lan.Id, Status = TenantUserStatus.Active, CreatedAt = Now.AddDays(-2) },
            new TenantUserEntity { TenantId = tenant, UserId = minh.Id, Status = TenantUserStatus.Active, CreatedAt = Now.AddDays(-40) });
        var pro = new SubscriptionEntity(lan.Id, tenant);
        pro.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, Now.AddDays(-10), SubscriptionTier.Pro);
        var endedMax = new SubscriptionEntity(minh.Id, tenant); // ended: Minh counts as Free
        endedMax.ActivateOrExtend(SubscriptionPlan.OneMonth, 1, Now.AddMonths(-2), SubscriptionTier.Max);
        db.AddRange(pro, endedMax);

        void Use(Guid tenantId, UserEntity user, AgentEntity agent, DateTime at, decimal cost) => db.Add(new AiUsageRecordEntity
        {
            TenantId = tenantId,
            UserId = user.Id,
            AgentId = agent.Id,
            AiModelDeploymentId = Guid.NewGuid(),
            Provider = "test",
            InputTokenCount = 100,
            OutputTokenCount = 50,
            EstimatedCostUsd = cost,
            CreatedAt = at
        });
        // 2026-12-06 18:30 UTC is already 7 December in Vietnam (UTC+7).
        Use(tenant, lan, repairs, new DateTime(2026, 12, 6, 18, 30, 0, DateTimeKind.Utc), 0.10m);
        Use(tenant, lan, repairs, new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc), 0.20m);
        Use(tenant, minh, rentals, new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc), 0.05m);
        Use(tenant, lan, rentals, new DateTime(2026, 11, 28, 2, 0, 0, DateTimeKind.Utc), 0.40m); // the week before
        Use(other, lan, repairs, new DateTime(2026, 12, 6, 2, 0, 0, DateTimeKind.Utc), 9m);       // another workspace
        db.Add(new SupportTicketEntity
        {
            TenantId = tenant,
            RequesterUserId = lan.Id,
            Subject = "Bike lock",
            Status = SupportTicketStatus.Open,
            CreatedAt = new DateTimeOffset(Now.AddDays(-1)),
            UpdatedAt = new DateTimeOffset(Now),
            LastMessageAt = new DateTimeOffset(Now)
        });
        await db.SaveChangesAsync();

        var stats = await new WorkspaceStatisticsReader(db).ReadAsync(tenant, 7, 420, Now, default);

        Assert.Equal(new DateOnly(2026, 12, 1), stats.From);
        Assert.Equal(new DateOnly(2026, 12, 7), stats.To);
        Assert.Equal(7, stats.Daily.Count);
        Assert.Equal(new StatisticsTotals(3, 2, 0.35m, 450, 1), stats.Current);
        Assert.Equal(new StatisticsTotals(1, 1, 0.40m, 150, 0), stats.Previous);
        Assert.Equal(1, stats.Daily.Single(day => day.Date == new DateOnly(2026, 12, 7)).AiRequests);
        Assert.Equal(2, stats.Daily.Single(day => day.Date == new DateOnly(2026, 12, 6)).ActiveUsers);
        Assert.All(stats.Daily.Where(day => day.Date < new DateOnly(2026, 12, 6)), day => Assert.Equal(0, day.AiRequests));
        Assert.Equal(["Repairs helper", "Rental desk"], stats.TopAgents.Select(agent => agent.Name));
        Assert.Equal("Lan Rider", stats.TopPeople[0].Name);
        Assert.Equal(new StatisticsMembers(2, 1, 1, 0, 0), stats.Members);
        Assert.Equal(new StatisticsSupport(1, 1, 0), stats.Support);
    }

    [Theory]
    [InlineData(14, 0)]
    [InlineData(30, 900)]
    public async Task Only_the_offered_periods_and_real_offsets_are_accepted(int days, int offset)
    {
        var service = new WorkspaceStatisticsService(new NeverRead(), new AlwaysMember(), TimeProvider.System);
        var result = await service.GetAsync(Guid.NewGuid(), Guid.NewGuid(), days, offset, default);
        Assert.Equal(WorkspaceStatisticsService.InvalidPeriod, result.Error);
    }

    private sealed class NeverRead : IWorkspaceStatisticsReader
    {
        public Task<WorkspaceStatisticsResponse> ReadAsync(Guid tenantId, int days, int offsetMinutes, DateTime nowUtc,
            CancellationToken cancellationToken) => throw new InvalidOperationException("not reached");
    }

    private sealed class AlwaysMember : Lumora.Core.Application.Features.Tenants.Interfaces.ITenantMembershipService
    {
        public Task<bool> IsActiveMemberAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(true);

        public Task<Guid?> GetDefaultActiveTenantIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Lumora.Core.Application.Features.Tenants.Contracts.TenantMembershipResponse>>
            ListActiveByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Lumora.Core.Application.Features.Tenants.Contracts.TenantMembershipResponse>>([]);
    }
}
