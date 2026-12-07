using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.EmailSettings;

public sealed record EmailSettingsResponse(
    string? FromName,
    string? FromLocalPart,
    string? FromDomain,
    string? ReplyTo,
    // The address emails are sent from now (the chosen one, else the server's).
    string EffectiveFrom,
    string DefaultFrom,
    IReadOnlyList<string> SenderDomains,
    bool ShowLogo,
    string? LogoUrl,
    string AccentColor,
    string? SupportEmail,
    string? FooterText,
    int RetentionDays,
    int MaxPerMinute,
    bool TestMode,
    string? TestRecipient,
    bool BlockUntranslated,
    bool DeliveryConfigured,
    bool CanManage,
    DateTime? UpdatedAt);

public sealed record UpdateEmailSettingsRequest(
    string? FromName,
    string? FromLocalPart,
    string? FromDomain,
    string? ReplyTo,
    bool ShowLogo,
    string? AccentColor,
    string? SupportEmail,
    string? FooterText,
    int RetentionDays,
    int MaxPerMinute,
    bool TestMode,
    string? TestRecipient,
    bool BlockUntranslated);

public enum EmailDnsRecordStatus
{
    Verified,
    Missing,
    // A record exists but does not have the expected value.
    Mismatch,
    LookupFailed,
    // The server has no DKIM selector for this domain, so there is nothing to check.
    NotConfigured
}

public sealed record EmailDnsRecordResponse(
    string Kind,
    string Type,
    string Host,
    string Value,
    EmailDnsRecordStatus Status,
    IReadOnlyList<string> Found);

public sealed record EmailSenderDomainResponse(string Domain, bool Ready, IReadOnlyList<EmailDnsRecordResponse> Records,
    DateTime CheckedAt);

public sealed record EmailSuppressionResponse(Guid Id, string Email, EmailSuppressionReason Reason, string? Note, DateTime CreatedAt,
    string? CreatedBy);

public sealed record AddEmailSuppressionRequest(string? Email, string? Note);

public sealed record EmailLayoutSlotResponse(string Name, string Description);

public sealed record EmailLayoutResponse(
    string Html,
    // 0 while the built-in layout is used.
    int Version,
    DateTime? UpdatedAt,
    string? UpdatedBy,
    string BuiltInHtml,
    IReadOnlyList<EmailLayoutSlotResponse> Slots,
    bool CanManage);

public sealed record SaveEmailLayoutRequest(string? Html, string? Note);

public sealed record EmailLayoutVersionResponse(int Version, string? Note, DateTime CreatedAt, string? CreatedBy, bool IsCurrent);

public sealed record PreviewEmailLayoutRequest(string? Html);

public sealed record EmailLayoutPreviewResponse(string Subject, string Html);

public sealed record EmailDeliveryResponse(
    Guid Id,
    string EventKey,
    string Language,
    string Recipient,
    string? SentTo,
    string Subject,
    EmailDeliveryStatus Status,
    string? Reason,
    string? Detail,
    bool IsTest,
    DateTime CreatedAt);

public sealed record EmailDeliveryStatsResponse(int Total, int Sent, int Failed, int Skipped, int RetentionDays);

public sealed record EmailDeliveryFilter(
    EmailDeliveryStatus? Status,
    string? EventKey,
    string? Search,
    DateTime? From,
    DateTime? To);
