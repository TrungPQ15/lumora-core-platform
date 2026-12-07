using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

/// <summary>
/// Every write is a single SQL statement committed on its own, outside the change tracker, so concurrent chats of the
/// same account cannot open two sessions and the chat's own unit of work is not touched.
/// </summary>
public sealed class UsageWindowRepository(CoreDbContext context) : IUsageWindowRepository
{
    public Task<UsageWindowEntity?> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        context.Set<UsageWindowEntity>().AsNoTracking()
            .SingleOrDefaultAsync(window => window.UserId == userId, cancellationToken);

    public async Task<UsageWindowEntity> OpenWindowsAsync(Guid userId, DateTime now, TimeSpan sessionLength,
        CancellationToken cancellationToken)
    {
        var sessionEndsBefore = now - sessionLength;
        await context.Database.ExecuteSqlAsync($"""
            INSERT INTO "UsageWindows" ("UserId", "SessionStartedAt", "WeeklyAnchorAt", "UpdatedAt")
            VALUES ({userId}, {now}, {now}, {now})
            ON CONFLICT ("UserId") DO UPDATE SET
                "SessionStartedAt" = CASE
                    WHEN "UsageWindows"."SessionStartedAt" IS NULL
                        OR "UsageWindows"."SessionStartedAt" <= {sessionEndsBefore}
                    THEN EXCLUDED."SessionStartedAt" ELSE "UsageWindows"."SessionStartedAt" END,
                "WeeklyAnchorAt" = COALESCE("UsageWindows"."WeeklyAnchorAt", EXCLUDED."WeeklyAnchorAt"),
                "UpdatedAt" = EXCLUDED."UpdatedAt"
            """, cancellationToken);
        return await GetAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("The usage window was not saved.");
    }

    public async Task<decimal> SumCostSinceAsync(Guid userId, DateTime since, CancellationToken cancellationToken) =>
        await context.Set<AiUsageRecordEntity>().AsNoTracking()
            .Where(record => record.UserId == userId && record.CreatedAt >= since)
            .SumAsync(record => record.EstimatedCostUsd ?? 0m, cancellationToken);
}
