using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Entities;

/// <summary>A global help article. Localized texts are jsonb objects keyed by locale (en, vi, ja, zh, ko).</summary>
public sealed class HelpArticleEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public HelpCategory Category { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string TitleJson { get; set; } = "{}";
    public string SummaryJson { get; set; } = "{}";
    /// <summary>Markdown body per locale.</summary>
    public string BodyJson { get; set; } = "{}";
    public int SortOrder { get; set; }
    public bool IsPublished { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}
