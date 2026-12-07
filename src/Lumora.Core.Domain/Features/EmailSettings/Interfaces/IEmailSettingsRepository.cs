using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public sealed record EmailDeliveryQuery(
    Guid? TenantId,
    EmailDeliveryStatus? Status,
    string? EventKey,
    string? Search,
    DateTime? From,
    DateTime? To);

public sealed record EmailDeliveryCounts(int Sent, int Failed, int Skipped);

public interface IEmailSettingsRepository
{
    Task<EmailSettingsEntity?> GetSettingsAsync(Guid tenantId, bool track, CancellationToken cancellationToken);
    Task AddSettingsAsync(EmailSettingsEntity settings, CancellationToken cancellationToken);

    Task<(IReadOnlyList<EmailSuppressionEntity> Items, int Total)> ListSuppressionsAsync(Guid tenantId, string? search, int skip,
        int take, CancellationToken cancellationToken);
    Task<EmailSuppressionEntity?> GetSuppressionAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<bool> IsSuppressedAsync(Guid tenantId, string email, CancellationToken cancellationToken);
    Task AddSuppressionAsync(EmailSuppressionEntity suppression, CancellationToken cancellationToken);
    void RemoveSuppression(EmailSuppressionEntity suppression);

    Task<EmailLayoutVersionEntity?> CurrentLayoutAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<EmailLayoutVersionEntity>> ListLayoutVersionsAsync(CancellationToken cancellationToken);
    Task<EmailLayoutVersionEntity?> GetLayoutVersionAsync(int version, CancellationToken cancellationToken);
    Task AddLayoutVersionAsync(EmailLayoutVersionEntity version, CancellationToken cancellationToken);

    Task AddDeliveryAsync(EmailDeliveryEntity delivery, CancellationToken cancellationToken);
    Task<int> CountSentSinceAsync(Guid? tenantId, DateTime since, CancellationToken cancellationToken);
    Task<(IReadOnlyList<EmailDeliveryEntity> Items, int Total)> ListDeliveriesAsync(EmailDeliveryQuery query, int skip, int take,
        CancellationToken cancellationToken);
    Task<EmailDeliveryCounts> CountDeliveriesAsync(EmailDeliveryQuery query, CancellationToken cancellationToken);
    /// <summary>Deletes a scope's deliveries older than the cut-off; returns how many.</summary>
    Task<int> DeleteDeliveriesBeforeAsync(Guid? tenantId, DateTime cutoff, CancellationToken cancellationToken);
}
