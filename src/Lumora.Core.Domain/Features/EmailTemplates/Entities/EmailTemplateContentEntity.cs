namespace Lumora.Core.Domain.Entities;

/// <summary>
/// One email (event) in one language for one scope: the platform default (TenantId null) or a tenant's override.
/// Holds the working draft and the published content; publishing snapshots a numbered version.
/// </summary>
public sealed class EmailTemplateContentEntity
{
    public const int MaxEventKeyLength = 100;
    public const int MaxLanguageLength = 10;
    public const int MaxSubjectLength = 200;
    public const int MaxPreheaderLength = 200;
    public const int MaxBodyLength = 100_000;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? TenantId { get; set; }
    public string EventKey { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;

    public string? DraftSubject { get; set; }
    public string? DraftPreheader { get; set; }
    public string? DraftBody { get; set; }
    public DateTime? DraftUpdatedAt { get; set; }
    public Guid? DraftUpdatedByUserId { get; set; }

    public string? PublishedSubject { get; set; }
    public string? PublishedPreheader { get; set; }
    public string? PublishedBody { get; set; }
    /// <summary>0 until the first publish.</summary>
    public int PublishedVersion { get; set; }
    public DateTime? PublishedAt { get; set; }
    public Guid? PublishedByUserId { get; set; }

    public bool HasDraft => DraftBody is not null;
    public bool IsPublished => PublishedVersion > 0;
}

/// <summary>The content of one published version, kept for history and restore.</summary>
public sealed class EmailTemplateVersionEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ContentId { get; set; }
    public int Version { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string? Preheader { get; set; }
    public string Body { get; set; } = string.Empty;
    public DateTime PublishedAt { get; set; }
    public Guid? PublishedByUserId { get; set; }
}
