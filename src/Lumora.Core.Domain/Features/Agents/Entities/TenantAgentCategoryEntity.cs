namespace Lumora.Core.Domain.Entities;

/// <summary>A category a tenant's agents can be filed under; each tenant keeps its own ordered list.</summary>
public sealed class TenantAgentCategoryEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
