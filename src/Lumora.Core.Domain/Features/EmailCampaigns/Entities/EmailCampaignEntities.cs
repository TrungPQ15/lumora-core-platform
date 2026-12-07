namespace Lumora.Core.Domain.Entities;

/// <summary>Email campaigns (2026-11-28): what an email to many people is for.</summary>
public enum EmailCampaignKind
{
    /// <summary>Marketing: people can opt out, and every email carries an unsubscribe link.</summary>
    Promotion = 1,
    /// <summary>A service message for everyone chosen; nobody can opt out. Can also go to the notification bell.</summary>
    Announcement = 2
}

public enum EmailCampaignStatus
{
    Draft = 1,
    /// <summary>Waits for <see cref="EmailCampaignEntity.ScheduledAt"/>.</summary>
    Scheduled = 2,
    /// <summary>The recipient list is fixed and emails are going out.</summary>
    Sending = 3,
    Sent = 4,
    /// <summary>Stopped while scheduled or sending; the people still waiting were not emailed.</summary>
    Cancelled = 5
}

/// <summary>
/// An email written once and sent to everyone in the workspace, or to departments and people (EC-D1..D6). The recipient
/// list is fixed when sending starts (<see cref="EmailCampaignRecipientEntity"/>).
/// </summary>
public sealed class EmailCampaignEntity
{
    public const int MaxNameLength = 200;
    public const int MaxTemplateKeyLength = 100;
    public const int MaxTargets = 500;
    public const int MaxLeaseOwnerLength = 100;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    /// <summary>Only for the people who manage campaigns; recipients see the subject.</summary>
    public string Name { get; set; } = string.Empty;
    public EmailCampaignKind Kind { get; set; } = EmailCampaignKind.Announcement;
    /// <summary>
    /// The workspace's own email template that is sent ("custom.{id}", Email templates). Its published content in the
    /// workspace's language is used when each email goes out.
    /// </summary>
    public string TemplateKey { get; set; } = string.Empty;

    /// <summary>Everyone with an active membership; otherwise the departments and people below.</summary>
    public bool EveryoneInWorkspace { get; set; }
    public List<Guid> DepartmentIds { get; set; } = [];
    public List<Guid> UserIds { get; set; } = [];
    /// <summary>Announcements only: also post the subject to each recipient's notification bell.</summary>
    public bool AlsoNotify { get; set; }

    public EmailCampaignStatus Status { get; set; } = EmailCampaignStatus.Draft;
    public DateTime? ScheduledAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    /// <summary>When the worker may continue after the per-minute limit was reached.</summary>
    public DateTime? NextAttemptAt { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }

    public int RecipientCount { get; set; }
    public int SentCount { get; set; }
    public int FailedCount { get; set; }
    public int SkippedCount { get; set; }

    public Guid? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Who started the sending (Send now or Schedule).</summary>
    public Guid? SentByUserId { get; set; }
    /// <summary>In the trash since; deleted for good when the retention ends.</summary>
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedByUserId { get; set; }
}

public enum EmailCampaignRecipientStatus
{
    Waiting = 1,
    Sent = 2,
    Failed = 3,
    /// <summary>Not emailed: opted out of promotions, suppressed, cancelled, or no longer a member.</summary>
    Skipped = 4
}

/// <summary>One person a campaign is sent to, fixed when sending starts.</summary>
public sealed class EmailCampaignRecipientEntity
{
    public const int MaxReasonLength = 50;
    public const int MaxDetailLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid CampaignId { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string Email { get; set; } = string.Empty;
    public string? Name { get; set; }
    public EmailCampaignRecipientStatus Status { get; set; } = EmailCampaignRecipientStatus.Waiting;
    /// <summary>A stable code (EmailCampaignReasons or EmailDeliveryReasons) the web shows in the user's language.</summary>
    public string? Reason { get; set; }
    public string? Detail { get; set; }
    public DateTime? SentAt { get; set; }
}

/// <summary>A person who does not want this workspace's promotions (EC-D1). Announcements still reach them.</summary>
public sealed class EmailCampaignOptOutEntity
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
