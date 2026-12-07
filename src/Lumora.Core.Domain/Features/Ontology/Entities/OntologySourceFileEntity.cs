using System.Text.Json;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

// A data file a pack's File datasource bindings read (matched by FileName); its rows become OntologyObjects.
public class OntologySourceFileEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid PackId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    // The stored bytes: container, blob name, ETag and content hash live only on the file (Phase 7 contract step).
    public Guid FileId { get; set; }
    public FileEntity File { get; set; } = null!;
    public OntologySourceFileStatus Status { get; set; } = OntologySourceFileStatus.Uploaded;
    // The published version whose bindings produced the current objects.
    public Guid? IndexedVersionId { get; set; }
    public int ObjectCount { get; set; }
    public int ErrorCount { get; set; }
    // Display-only list of the first row errors ({ sheet, row, message }); never queried.
    public JsonDocument? IndexErrors { get; set; }
    public Guid UploadedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? IndexedAt { get; set; }

    public OntologyPackEntity Pack { get; set; } = null!;
}
