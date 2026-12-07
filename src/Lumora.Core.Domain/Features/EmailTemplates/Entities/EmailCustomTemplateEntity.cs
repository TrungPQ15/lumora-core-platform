namespace Lumora.Core.Domain.Entities;

/// <summary>
/// A workspace's own email template (2026-11-28), written in Email templates and chosen by email campaigns. Its content
/// lives in <see cref="EmailTemplateContentEntity"/> under the event key "custom.{Id:N}", so it has the same languages,
/// drafts, publishing and versions as Lumora's own emails.
/// </summary>
public sealed class EmailCustomTemplateEntity
{
    public const int MaxNameLength = 200;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public Guid? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>In the trash since; deleted for good with its content when the retention ends.</summary>
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
}
