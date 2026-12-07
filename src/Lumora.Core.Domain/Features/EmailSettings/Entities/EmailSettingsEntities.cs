namespace Lumora.Core.Domain.Entities;

/// <summary>
/// How a tenant's emails are sent: the sender, branding in the layout and delivery rules. A tenant without a row uses
/// the defaults below and the server's sender address.
/// </summary>
public sealed class EmailSettingsEntity
{
    public const int MaxFromNameLength = 100;
    public const int MaxLocalPartLength = 64;
    public const int MaxDomainLength = 253;
    public const int MaxAddressLength = 254;
    public const int MaxFooterLength = 500;
    public const int DefaultRetentionDays = 90;
    public const int MinRetentionDays = 7;
    public const int MaxRetentionDays = 730;
    public const int DefaultMaxPerMinute = 60;
    public const int MaxMaxPerMinute = 1000;

    public Guid TenantId { get; set; }

    /// <summary>Shown as the sender name; empty uses the workspace name.</summary>
    public string? FromName { get; set; }
    /// <summary>With <see cref="FromDomain"/>, the sender address; the domain must be one the server can send from.</summary>
    public string? FromLocalPart { get; set; }
    public string? FromDomain { get; set; }
    public string? ReplyTo { get; set; }

    public bool ShowLogo { get; set; } = true;
    /// <summary>"#rrggbb"; empty uses the Lumora default.</summary>
    public string? AccentColor { get; set; }
    public string? SupportEmail { get; set; }
    public string? FooterText { get; set; }

    public int RetentionDays { get; set; } = DefaultRetentionDays;
    public int MaxPerMinute { get; set; } = DefaultMaxPerMinute;
    /// <summary>Every email goes to <see cref="TestRecipient"/> instead of the real recipient.</summary>
    public bool TestMode { get; set; }
    public string? TestRecipient { get; set; }
    /// <summary>Skip an email that has no text in the workspace language instead of sending it in English.</summary>
    public bool BlockUntranslated { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}

public enum EmailSuppressionReason
{
    Manual = 1,
    /// <summary>The mail server refused the address permanently.</summary>
    Rejected = 2
}

/// <summary>An address a tenant's emails are never sent to.</summary>
public sealed class EmailSuppressionEntity
{
    public const int MaxNoteLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid TenantId { get; set; }
    /// <summary>Lower case.</summary>
    public string Email { get; set; } = string.Empty;
    public EmailSuppressionReason Reason { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}

/// <summary>A saved version of the platform email layout; the highest version is the one in use.</summary>
public sealed class EmailLayoutVersionEntity
{
    public const int MaxHtmlLength = 100_000;
    public const int MaxNoteLength = 200;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public int Version { get; set; }
    public string Html { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Guid? CreatedByUserId { get; set; }
}

public enum EmailDeliveryStatus
{
    Sent = 1,
    Failed = 2,
    Skipped = 3
}

/// <summary>One email Lumora tried to send. Kept for the tenant's retention period.</summary>
public sealed class EmailDeliveryEntity
{
    public const int MaxEventKeyLength = 100;
    public const int MaxReasonLength = 50;
    public const int MaxDetailLength = 500;
    public const int MaxSubjectLength = 300;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    /// <summary>Null for platform emails such as sign-up verification.</summary>
    public Guid? TenantId { get; set; }
    public string EventKey { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public string Recipient { get; set; } = string.Empty;
    /// <summary>Where it actually went: differs from <see cref="Recipient"/> in test mode.</summary>
    public string? SentTo { get; set; }
    public string Subject { get; set; } = string.Empty;
    public EmailDeliveryStatus Status { get; set; }
    /// <summary>A stable code for failed and skipped emails (see <c>EmailDeliveryReasons</c>).</summary>
    public string? Reason { get; set; }
    public string? Detail { get; set; }
    public bool IsTest { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
