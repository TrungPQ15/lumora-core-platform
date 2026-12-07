using Lumora.Core.Domain.Enums;
using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

public class TenantEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Name { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string? DisplayName { get; set; }
    public string? Description { get; set; }
    public TenantAccessMode AccessMode { get; set; }
    public bool IsActive { get; set; } = true;
    // In the trash since (deletion and retention, 2026-11-26): hidden, restorable until its retention period deletes it.
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
    public string? LogoBlobContainer { get; set; }
    public string? LogoBlobName { get; set; }
    public string? PrimaryColor { get; set; }
    /// <summary>The language emails to this tenant's people are written in when it has that translation (en, vi, …).</summary>
    public string? PreferredLanguage { get; set; }
    public JsonDocument? Metadata { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<TenantDomainEntity> Domains { get; set; } = new List<TenantDomainEntity>();
    public ICollection<TenantUserEntity> TenantUsers { get; set; } = new List<TenantUserEntity>();
}