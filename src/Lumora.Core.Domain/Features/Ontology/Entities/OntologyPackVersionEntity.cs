using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// A numbered version of a pack. A Draft is editable; a Published version never changes.
public class OntologyPackVersionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public int Number { get; set; }
    public OntologyPackVersionStatus Status { get; set; } = OntologyPackVersionStatus.Draft;
    // Markdown describing the workflows the pack supports; given to agents as reference data.
    public string? OperationalSpec { get; set; }
    public string? Notes { get; set; }
    // Phase 23: API names of the packs this version imports (their latest published versions are read with it).
    public List<string> Imports { get; set; } = [];
    // SHA-256 of the canonical export, set on publish so identical content is recognizable.
    public string? ContentHash { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? PublishedByUserId { get; set; }
    public DateTime? PublishedAt { get; set; }

    public OntologyPackEntity Pack { get; set; } = null!;
    public List<OntologyDefinitionEntity> Definitions { get; set; } = [];
}
