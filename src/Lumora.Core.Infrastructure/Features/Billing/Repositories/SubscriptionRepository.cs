using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;

namespace Lumora.Core.Infrastructure.Repositories;

public class SubscriptionRepository : BaseRepository<SubscriptionEntity>, ISubscriptionRepository
{
    public SubscriptionRepository(CoreDbContext context) : base(context)
    {
    }

    public Task<SubscriptionEntity?> GetAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        _dbSet.AsTracking().SingleOrDefaultAsync(
            subscription => subscription.UserId == userId && subscription.TenantId == tenantId, cancellationToken);

    public Task<SubscriptionEntity?> GetByStripeCustomerIdAsync(string customerId, CancellationToken cancellationToken) =>
        _dbSet.AsTracking().SingleOrDefaultAsync(subscription => subscription.StripeCustomerId == customerId, cancellationToken);

    public async Task LockBillingUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        // Transaction-scoped, including the first checkout before a subscription row exists.
        await _context.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({userId.ToString()}, 73421))", cancellationToken);
    }

    public Task<bool> HasWebhookReceiptAsync(string eventId, CancellationToken cancellationToken) =>
        _context.Set<StripeWebhookReceiptEntity>().AnyAsync(receipt => receipt.EventId == eventId, cancellationToken);

    public async Task AddWebhookReceiptAsync(StripeWebhookReceiptEntity receipt, CancellationToken cancellationToken) =>
        await _context.Set<StripeWebhookReceiptEntity>().AddAsync(receipt, cancellationToken);

    public async Task<(IReadOnlyList<SubscriptionEntity> Items, int Total)> ListAsync(Guid tenantId, string? search,
        SubscriptionTier? tier, DateTime now, int skip, int take, CancellationToken cancellationToken)
    {
        var query = Listed(tenantId, search).Include(subscription => subscription.User).AsQueryable();
        if (tier is { } chosen) query = InTier(query, chosen, now);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(subscription => subscription.ExpiresAt > now)
            .ThenByDescending(subscription => subscription.UpdatedAt)
            .Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyDictionary<SubscriptionTier, int>> CountByTierAsync(Guid tenantId, string? search,
        DateTime now, CancellationToken cancellationToken)
    {
        var counts = new Dictionary<SubscriptionTier, int>();
        foreach (var tier in Enum.GetValues<SubscriptionTier>())
            counts[tier] = await InTier(Listed(tenantId, search), tier, now).CountAsync(cancellationToken);
        return counts;
    }

    public async Task<IReadOnlyList<SubscriptionEntity>> ListEndingBetweenAsync(DateTime from, DateTime to, int take,
        CancellationToken cancellationToken) =>
        await _dbSet.AsNoTracking().Include(subscription => subscription.User)
            .Where(subscription => subscription.ExpiresAt >= from && subscription.ExpiresAt < to &&
                subscription.ExpiresAt > subscription.CreatedAt.AddSeconds(1))
            .OrderBy(subscription => subscription.ExpiresAt)
            .Take(take)
            .ToListAsync(cancellationToken);

    // Accounts that have or had paid access. Rows created for a checkout that never completed have none to list;
    // a plan set by hand and ended at once still counts.
    private IQueryable<SubscriptionEntity> Listed(Guid tenantId, string? search)
    {
        var query = _dbSet.AsNoTracking().Where(subscription => subscription.TenantId == tenantId && (
            subscription.ExpiresAt > subscription.CreatedAt.AddMinutes(1) ||
            subscription.StripeSubscriptionId != null || subscription.AccessMethod != null));
        if (search is null) return query;
        var term = search.ToLowerInvariant();
        return query.Where(subscription => subscription.User.Email.ToLower().Contains(term) ||
            (subscription.User.FullName != null && subscription.User.FullName.ToLower().Contains(term)));
    }

    // The tier in force at now, as SubscriptionEntity.TierAt reads it: Free is ended access, and a scheduled tier
    // counts from its date.
    private static IQueryable<SubscriptionEntity> InTier(IQueryable<SubscriptionEntity> query, SubscriptionTier tier,
        DateTime now) => tier == SubscriptionTier.Free
        ? query.Where(subscription => subscription.ExpiresAt <= now)
        : query.Where(subscription => subscription.ExpiresAt > now &&
            ((subscription.ScheduledTier != null && subscription.ScheduledTierAt <= now &&
                subscription.ScheduledTier == tier) ||
             ((subscription.ScheduledTier == null || subscription.ScheduledTierAt == null ||
                subscription.ScheduledTierAt > now) && subscription.Tier == tier)));
}
