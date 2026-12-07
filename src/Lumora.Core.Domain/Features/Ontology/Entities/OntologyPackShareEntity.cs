using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// Phase 13 (P13-D2): a person an ontology is shared with, and what they may do with it. The pack's creator is its owner.
public class OntologyPackShareEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public Guid UserId { get; set; }
    public OntologyPackPermission Permissions { get; set; }
    public Guid SharedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
