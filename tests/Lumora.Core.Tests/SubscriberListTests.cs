using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class SubscriberListTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public async Task Counts_every_tier_for_the_search_and_matches_each_filter()
    {
        await using var db = InMemoryAppDb.Create();
        var now = DateTime.UtcNow.AddMinutes(5);
        Add(db, "pro@bike-rental.test", SubscriptionTier.Pro, now.AddMonths(1), now);
        Add(db, "second.pro@bike-rental.test", SubscriptionTier.Pro, now.AddMonths(2), now);
        Add(db, "ultra@bike-rental.test", SubscriptionTier.Ultra, now.AddYears(1), now);
        // Bought Ultra, with a change to Max that has already taken effect.
        Add(db, "moved@bike-rental.test", SubscriptionTier.Ultra, now.AddMonths(1), now)
            .ScheduleTier(SubscriptionTier.Max, now.AddDays(-1), now.AddDays(-2));
        // Ended by hand right after it was set.
        Add(db, "ended@bike-rental.test", SubscriptionTier.Pro, now.AddMonths(1), now)
            .Grant(SubscriptionTier.Free, SubscriptionPlan.OneMonth, now, now.AddMinutes(-5));
        // A checkout that never completed has no access to list.
        db.Add(new SubscriptionEntity(AddUser(db, "abandoned@bike-rental.test").Id, Tenant));
        // Paid access in another tenant is not listed here.
        Add(db, "other.office@bike-rental.test", SubscriptionTier.Pro, now.AddMonths(1), now, Guid.NewGuid());
        await db.SaveChangesAsync();
        var repository = new SubscriptionRepository(db);

        var counts = await repository.CountByTierAsync(Tenant, null, now, default);

        Assert.Equal(2, counts[SubscriptionTier.Pro]);
        Assert.Equal(1, counts[SubscriptionTier.Max]);
        Assert.Equal(1, counts[SubscriptionTier.Ultra]);
        Assert.Equal(1, counts[SubscriptionTier.Free]);
        foreach (var (tier, count) in counts)
        {
            var (items, total) = await repository.ListAsync(Tenant, null, tier, now, 0, 25, default);
            Assert.Equal(count, total);
            Assert.All(items, item => Assert.Equal(tier, item.TierAt(now)));
        }
        Assert.Equal(5, (await repository.ListAsync(Tenant, null, null, now, 0, 25, default)).Total);
        var searched = await repository.CountByTierAsync(Tenant, "second", now, default);
        Assert.Equal(1, searched.Values.Sum());
        Assert.Equal(1, searched[SubscriptionTier.Pro]);
    }

    private static SubscriptionEntity Add(CoreTestDbContext db, string email, SubscriptionTier tier, DateTime until, DateTime now,
        Guid? tenant = null)
    {
        var subscription = new SubscriptionEntity(AddUser(db, email).Id, tenant ?? Tenant);
        subscription.Grant(tier, SubscriptionPlan.OneMonth, until, now.AddDays(-3));
        db.Add(subscription);
        return subscription;
    }

    private static UserEntity AddUser(CoreTestDbContext db, string email)
    {
        var user = new UserEntity { Id = Guid.NewGuid(), Email = email };
        db.Add(user);
        return user;
    }
}
