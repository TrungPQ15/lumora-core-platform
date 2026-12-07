namespace Lumora.Core.Domain.Entities;

/// <summary>The public documents every user agrees to.</summary>
public enum LegalDocumentKind
{
    Privacy = 1,
    Terms = 2
}

/// <summary>The unpublished edit of one document in one language, for the platform or one tenant.</summary>
public sealed class LegalDocumentDraftEntity
{
    public const int MaxTitleLength = 200;
    public const int MaxBodyLength = 200_000;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The tenant whose own document this is; null for the platform's.</summary>
    public Guid? TenantId { get; set; }
    public LegalDocumentKind Kind { get; set; }
    public string Language { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    /// <summary>Markdown.</summary>
    public string Body { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>
/// A published version of a document (all languages together). Version 0 is the built-in text and is not stored.
/// A tenant that publishes its own document numbers its versions from 1 and stops using the platform's.
/// </summary>
public sealed class LegalDocumentVersionEntity
{
    public const int MaxNoteLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>The tenant whose own document this is; null for the platform's.</summary>
    public Guid? TenantId { get; set; }
    public LegalDocumentKind Kind { get; set; }
    public int Version { get; set; }
    /// <summary>What changed, shown to users who are asked to accept again.</summary>
    public string? Note { get; set; }
    /// <summary>Users who accepted an earlier version are asked to accept this one.</summary>
    public bool RequiresAcceptance { get; set; }
    public DateTime PublishedAt { get; set; } = DateTime.UtcNow;
    public Guid? PublishedByUserId { get; set; }
}

/// <summary>The text of a published version in one language.</summary>
public sealed class LegalDocumentTextEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid VersionId { get; set; }
    public string Language { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
}

/// <summary>A user agreed to a version of a document.</summary>
public sealed class LegalAcceptanceEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    /// <summary>Whose document was accepted: a tenant's own, or null for the platform's.</summary>
    public Guid? TenantId { get; set; }
    public LegalDocumentKind Kind { get; set; }
    public int Version { get; set; }
    public DateTime AcceptedAt { get; set; } = DateTime.UtcNow;
}
