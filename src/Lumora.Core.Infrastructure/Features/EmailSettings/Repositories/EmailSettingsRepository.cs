using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class EmailSettingsRepository(CoreDbContext context) : IEmailSettingsRepository
{
    private DbSet<EmailSettingsEntity> Settings => context.Set<EmailSettingsEntity>();
    private DbSet<EmailSuppressionEntity> Suppressions => context.Set<EmailSuppressionEntity>();
    private DbSet<EmailLayoutVersionEntity> Layouts => context.Set<EmailLayoutVersionEntity>();
    private DbSet<EmailDeliveryEntity> Deliveries => context.Set<EmailDeliveryEntity>();

    public Task<EmailSettingsEntity?> GetSettingsAsync(Guid tenantId, bool track, CancellationToken cancellationToken) =>
        (track ? Settings.AsTracking() : Settings.AsNoTracking())
            .SingleOrDefaultAsync(settings => settings.TenantId == tenantId, cancellationToken);

    public async Task AddSettingsAsync(EmailSettingsEntity settings, CancellationToken cancellationToken) =>
        await Settings.AddAsync(settings, cancellationToken);

    public async Task<(IReadOnlyList<EmailSuppressionEntity> Items, int Total)> ListSuppressionsAsync(Guid tenantId, string? search,
        int skip, int take, CancellationToken cancellationToken)
    {
        var query = Suppressions.AsNoTracking().Where(suppression => suppression.TenantId == tenantId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(suppression => suppression.Email.Contains(term));
        }
        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(suppression => suppression.CreatedAt).Skip(skip).Take(take)
            .ToListAsync(cancellationToken);
        return (items, total);
    }

    public Task<EmailSuppressionEntity?> GetSuppressionAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        Suppressions.AsTracking().SingleOrDefaultAsync(suppression => suppression.TenantId == tenantId && suppression.Id == id,
            cancellationToken);

    public Task<bool> IsSuppressedAsync(Guid tenantId, string email, CancellationToken cancellationToken)
    {
        var normalized = email.Trim().ToLowerInvariant();
        return Suppressions.AnyAsync(suppression => suppression.TenantId == tenantId && suppression.Email == normalized,
            cancellationToken);
    }

    public async Task AddSuppressionAsync(EmailSuppressionEntity suppression, CancellationToken cancellationToken) =>
        await Suppressions.AddAsync(suppression, cancellationToken);

    public void RemoveSuppression(EmailSuppressionEntity suppression) => Suppressions.Remove(suppression);

    public Task<EmailLayoutVersionEntity?> CurrentLayoutAsync(CancellationToken cancellationToken) =>
        Layouts.AsNoTracking().OrderByDescending(version => version.Version).FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<EmailLayoutVersionEntity>> ListLayoutVersionsAsync(CancellationToken cancellationToken) =>
        await Layouts.AsNoTracking().OrderByDescending(version => version.Version).ToListAsync(cancellationToken);

    public Task<EmailLayoutVersionEntity?> GetLayoutVersionAsync(int version, CancellationToken cancellationToken) =>
        Layouts.AsNoTracking().SingleOrDefaultAsync(item => item.Version == version, cancellationToken);

    public async Task AddLayoutVersionAsync(EmailLayoutVersionEntity version, CancellationToken cancellationToken) =>
        await Layouts.AddAsync(version, cancellationToken);

    public async Task AddDeliveryAsync(EmailDeliveryEntity delivery, CancellationToken cancellationToken) =>
        await Deliveries.AddAsync(delivery, cancellationToken);

    public Task<int> CountSentSinceAsync(Guid? tenantId, DateTime since, CancellationToken cancellationToken) =>
        Deliveries.CountAsync(delivery => delivery.TenantId == tenantId && delivery.Status == EmailDeliveryStatus.Sent &&
            delivery.CreatedAt >= since, cancellationToken);

    public async Task<(IReadOnlyList<EmailDeliveryEntity> Items, int Total)> ListDeliveriesAsync(EmailDeliveryQuery query, int skip,
        int take, CancellationToken cancellationToken)
    {
        var filtered = Filter(query);
        var total = await filtered.CountAsync(cancellationToken);
        var items = await filtered.OrderByDescending(delivery => delivery.CreatedAt).ThenByDescending(delivery => delivery.Id)
            .Skip(skip).Take(take).ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<EmailDeliveryCounts> CountDeliveriesAsync(EmailDeliveryQuery query, CancellationToken cancellationToken)
    {
        var counts = await Filter(query with { Status = null }).GroupBy(delivery => delivery.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        int Of(EmailDeliveryStatus status) => counts.FirstOrDefault(item => item.Status == status)?.Count ?? 0;
        return new(Of(EmailDeliveryStatus.Sent), Of(EmailDeliveryStatus.Failed), Of(EmailDeliveryStatus.Skipped));
    }

    public async Task<int> DeleteDeliveriesBeforeAsync(Guid? tenantId, DateTime cutoff, CancellationToken cancellationToken)
    {
        // A bounded batch per call keeps each send cheap; later sends remove the rest.
        var expired = await Deliveries.AsTracking().Where(delivery => delivery.TenantId == tenantId && delivery.CreatedAt < cutoff)
            .OrderBy(delivery => delivery.CreatedAt).Take(500).ToListAsync(cancellationToken);
        Deliveries.RemoveRange(expired);
        return expired.Count;
    }

    private IQueryable<EmailDeliveryEntity> Filter(EmailDeliveryQuery query)
    {
        var deliveries = Deliveries.AsNoTracking().Where(delivery => delivery.TenantId == query.TenantId);
        if (query.Status is { } status) deliveries = deliveries.Where(delivery => delivery.Status == status);
        if (!string.IsNullOrWhiteSpace(query.EventKey)) deliveries = deliveries.Where(delivery => delivery.EventKey == query.EventKey);
        if (query.From is { } from) deliveries = deliveries.Where(delivery => delivery.CreatedAt >= from);
        if (query.To is { } to) deliveries = deliveries.Where(delivery => delivery.CreatedAt < to);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLower();
            deliveries = deliveries.Where(delivery => delivery.Recipient.ToLower().Contains(term) ||
                delivery.Subject.ToLower().Contains(term));
        }
        return deliveries;
    }
}
