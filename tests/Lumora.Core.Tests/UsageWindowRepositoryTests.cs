using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

/// <summary>The model cost that counts toward a paid tier's chat limit (docs/billing-tiers-usage-limits-plan.md).</summary>
public sealed class UsageWindowRepositoryTests
{
    [Fact]
    // Every model call counts, agent evaluations included (decided 2026-11-20).
    public async Task SumCostSince_CountsChatGroupRunsAndEvaluations_ButNotOtherUsersOrOlderRecords()
    {
        await using var db = InMemoryAppDb.Create();
        var userId = Guid.NewGuid();
        var since = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
        db.Set<AiUsageRecordEntity>().AddRange(
            Record(userId, since.AddMinutes(5), 0.40m, record => { record.MessageId = Guid.NewGuid(); record.SessionId = Guid.NewGuid(); }),
            Record(userId, since.AddMinutes(10), 0.25m, record => record.GroupRunId = Guid.NewGuid()),
            Record(userId, since.AddMinutes(15), 3.00m, record => record.EvaluationRunId = Guid.NewGuid()),
            Record(userId, since.AddMinutes(-1), 1.00m, record => record.GroupRunId = Guid.NewGuid()),
            Record(Guid.NewGuid(), since.AddMinutes(5), 2.00m, record => record.GroupRunId = Guid.NewGuid()),
            Record(userId, since.AddMinutes(20), null, record => record.GroupRunId = Guid.NewGuid()));
        await db.SaveChangesAsync();

        var total = await new UsageWindowRepository(db).SumCostSinceAsync(userId, since, default);

        Assert.Equal(3.65m, total);
    }

    private static AiUsageRecordEntity Record(Guid userId, DateTime createdAt, decimal? cost, Action<AiUsageRecordEntity> source)
    {
        var record = new AiUsageRecordEntity
        {
            TenantId = Guid.NewGuid(),
            UserId = userId,
            AgentId = Guid.NewGuid(),
            AiModelDeploymentId = Guid.NewGuid(),
            Provider = "test",
            CreatedAt = createdAt,
            EstimatedCostUsd = cost,
        };
        source(record);
        return record;
    }
}
