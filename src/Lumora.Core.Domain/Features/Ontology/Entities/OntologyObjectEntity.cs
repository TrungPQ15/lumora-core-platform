using System.Text.Json;

namespace Lumora.Core.Domain.Entities;

// One object of a pack's object type. Properties holds typed values keyed by property API name; values are
// filtered and sorted in PostgreSQL through jsonb operators. File objects point at their source file.
public class OntologyObjectEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public string ObjectType { get; set; } = string.Empty;
    public string PrimaryKey { get; set; } = string.Empty;
    public string? Title { get; set; }
    public JsonDocument Properties { get; set; } = JsonDocument.Parse("{}");
    public Guid? SourceFileId { get; set; }
    // Concurrency token: every action edit increments it, so two concurrent edits cannot both commit.
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
