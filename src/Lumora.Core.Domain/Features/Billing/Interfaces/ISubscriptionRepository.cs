using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

public interface ISubscriptionRepository : IRepository<SubscriptionEntity>
{
    /// <summary>The account's subscription in one tenant.</summary>
    Task<SubscriptionEntity?> GetAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken);

    Task<SubscriptionEntity?> GetByStripeCustomerIdAsync(string customerId, CancellationToken cancellationToken);
    Task LockBillingUserAsync(Guid userId, CancellationToken cancellationToken);
    Task<bool> HasWebhookReceiptAsync(string eventId, CancellationToken cancellationToken);
    Task AddWebhookReceiptAsync(StripeWebhookReceiptEntity receipt, CancellationToken cancellationToken);

    /// <summary>
    /// Accounts that have or had paid access in <paramref name="tenantId"/>, newest change first, with their user.
    /// <paramref name="tier"/> Free lists ended access; a paid tier lists active access of that tier.
    /// <paramref name="search"/> matches email or name.
    /// </summary>
    Task<(IReadOnlyList<SubscriptionEntity> Items, int Total)> ListAsync(Guid tenantId, string? search,
        SubscriptionTier? tier, DateTime now, int skip, int take, CancellationToken cancellationToken);

    /// <summary>
    /// How many of those accounts match <paramref name="search"/> in each tier in force at <paramref name="now"/>;
    /// Free counts ended access.
    /// </summary>
    Task<IReadOnlyDictionary<SubscriptionTier, int>> CountByTierAsync(Guid tenantId, string? search, DateTime now,
        CancellationToken cancellationToken);

    /// <summary>
    /// Subscriptions in every tenant whose paid access ends in [<paramref name="from"/>, <paramref name="to"/>), with
    /// their user, earliest end first (billing reminders). Rows of a checkout that never completed are left out.
    /// </summary>
    Task<IReadOnlyList<SubscriptionEntity>> ListEndingBetweenAsync(DateTime from, DateTime to, int take,
        CancellationToken cancellationToken);
}
