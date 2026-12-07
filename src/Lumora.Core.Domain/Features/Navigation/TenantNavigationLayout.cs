namespace Lumora.Core.Domain.Entities
{
    /// <summary>
    /// How a tenant groups its menu, arranged by an administrator for everyone in the tenant. <see cref="GroupsJson"/>
    /// holds the groups (id, label or message key, menu addresses); without a row the web app's default layout applies.
    /// </summary>
    public class TenantNavigationLayoutEntity
    {
        public Guid TenantId { get; set; }
        public string GroupsJson { get; set; } = "[]";
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public Guid? UpdatedByUserId { get; set; }
    }
}

namespace Lumora.Core.Domain.Interfaces
{
    using Lumora.Core.Domain.Entities;

    public interface ITenantNavigationLayoutRepository
    {
        // Tracked, for updates.
        Task<TenantNavigationLayoutEntity?> GetAsync(Guid tenantId, CancellationToken cancellationToken);
        void Add(TenantNavigationLayoutEntity layout);
        void Remove(TenantNavigationLayoutEntity layout);
        Task SaveChangesAsync(CancellationToken cancellationToken);
    }
}
