using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// A named bundle of ontology definitions for one use case, for example "Estimates_Demo".
public class OntologyPackEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string ApiName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public OntologyVisibility Visibility { get; set; } = OntologyVisibility.Normal;
    public List<string> Groups { get; set; } = [];
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ArchivedAt { get; set; }
    // Phase 12: the uploaded model (.ttl) and mapping (.r2rml.ttl) files, and what the last conversion read (jsonb).
    public Guid? ModelFileId { get; set; }
    public Guid? MappingFileId { get; set; }
    public System.Text.Json.JsonDocument? ModelSummary { get; set; }
    // Phase 23: set on packs that ship with the code (AddLumoraOntologyPack); such packs are read-only in the tenant.
    public string? SystemKey { get; set; }
    // Phase 24: the Lumora default this pack is based on (the ontology file, jsonb) and the hash of its definitions, so an
    // update from Lumora can be merged with the pack's own changes.
    public System.Text.Json.JsonDocument? SystemBase { get; set; }
    public string? SystemBaseHash { get; set; }

    public List<OntologyPackVersionEntity> Versions { get; set; } = [];
}
