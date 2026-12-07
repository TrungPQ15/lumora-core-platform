namespace Lumora.Core.Domain.Entities;

// One uploaded file: storage facts only. Ownership, purpose relations and access live in the records that use it;
// the blob path holds immutable identifiers only (tenants/{tenant}/files/{id}/original; files from before Phase 15 keep their workspace path).
public class FileEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid UploadedByUserId { get; set; }
    public Enums.FilePurpose Purpose { get; set; }
    // Display name; never part of the path.
    public string Name { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    // Computed by the server from the stored bytes (hex, lower case).
    public string? ContentSha256 { get; set; }
    public string BlobContainer { get; set; } = string.Empty;
    public string BlobName { get; set; } = string.Empty;
    public string? ETag { get; set; }
    public Enums.FileStatus Status { get; set; } = Enums.FileStatus.Pending;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? AvailableAt { get; set; }
    public DateTime? DeletedAt { get; set; }

    public List<FileDerivedArtifactEntity> Artifacts { get; set; } = [];
}

// A file made from another (a spreadsheet's sheet as CSV), stored beside it under derived/{kind}/{name}.
public class FileDerivedArtifactEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public Guid FileId { get; set; }
    public Enums.FileArtifactKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ContentType { get; set; } = string.Empty;
    public string? BlobName { get; set; }
    public long SizeBytes { get; set; }
    public Enums.FileArtifactStatus Status { get; set; }
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
