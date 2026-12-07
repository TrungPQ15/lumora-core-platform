using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.EmailCampaigns;

/// <summary>A campaign as the page saves it: its template, kind and audience (EC-D2, EC-D4).</summary>
public sealed record SaveEmailCampaignRequest(
    string Name,
    EmailCampaignKind Kind,
    string TemplateKey,
    bool EveryoneInWorkspace,
    IReadOnlyList<Guid>? DepartmentIds,
    IReadOnlyList<Guid>? UserIds,
    bool AlsoNotify = false);

/// <summary>Send now (no time) or at a time in the future.</summary>
public sealed record SendEmailCampaignRequest(DateTime? ScheduledAt = null);

public sealed record EmailCampaignAudienceRequest(bool EveryoneInWorkspace, IReadOnlyList<Guid>? DepartmentIds, IReadOnlyList<Guid>? UserIds,
    EmailCampaignKind Kind = EmailCampaignKind.Announcement);

/// <summary>How many people the audience reaches now, and how many of them opted out of promotions.</summary>
public sealed record EmailCampaignAudienceResponse(int Count, int OptedOut);

public sealed record EmailCampaignPreviewResponse(string Subject, string Html, string Language);

/// <summary>Preview or test a template as a campaign of this kind would send it.</summary>
public sealed record EmailCampaignPreviewRequest(string TemplateKey, EmailCampaignKind Kind);

/// <summary>A workspace template a campaign can send; only templates with a published language can be sent.</summary>
public sealed record EmailCampaignTemplateOption(string Key, string Name, string? Subject, IReadOnlyList<string> PublishedLanguages,
    DateTime UpdatedAt);

public sealed record EmailCampaignDepartmentTarget(Guid Id, string Name, int MemberCount);
public sealed record EmailCampaignPersonTarget(Guid Id, string Email, string? FullName, string? AvatarUrl);

public sealed record EmailCampaignResponse(
    Guid Id,
    string Name,
    EmailCampaignKind Kind,
    string TemplateKey,
    /// <summary>Null when the template was deleted.</summary>
    string? TemplateName,
    /// <summary>The template's published subject in the workspace's language (placeholders not filled), or null.</summary>
    string? Subject,
    bool EveryoneInWorkspace,
    IReadOnlyList<EmailCampaignDepartmentTarget> Departments,
    IReadOnlyList<EmailCampaignPersonTarget> People,
    bool AlsoNotify,
    EmailCampaignStatus Status,
    DateTime? ScheduledAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    DateTime? CancelledAt,
    EmailCampaignCounts Counts,
    string? CreatedByName,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string? SentByName);

public sealed record EmailCampaignCounts(int Recipients, int Sent, int Failed, int Skipped, int Waiting);

public sealed record EmailCampaignSummaryResponse(
    Guid Id,
    string Name,
    EmailCampaignKind Kind,
    string? TemplateName,
    string? Subject,
    EmailCampaignStatus Status,
    bool EveryoneInWorkspace,
    int DepartmentCount,
    int PersonCount,
    DateTime? ScheduledAt,
    DateTime? CompletedAt,
    EmailCampaignCounts Counts,
    DateTime UpdatedAt);

/// <summary>A page of campaigns, with how many the workspace has in each status (for the filter tabs).</summary>
public sealed record EmailCampaignPageResponse(PagedResult<EmailCampaignSummaryResponse> Page, IReadOnlyDictionary<string, int> StatusCounts);

public sealed record EmailCampaignQuery(EmailCampaignStatus? Status, string? Search, int Page = 1, int PageSize = 20);

public sealed record EmailCampaignRecipientResponse(
    Guid UserId,
    string Email,
    string? FullName,
    EmailCampaignRecipientStatus Status,
    string? Reason,
    string? Detail,
    DateTime? SentAt);

public sealed record EmailCampaignRecipientQuery(EmailCampaignRecipientStatus? Status, string? Search, int Page = 1, int PageSize = 20);

/// <summary>The signed-in person's choice for this workspace's promotions (Settings › Notifications).</summary>
public sealed record EmailCampaignPreferenceResponse(bool Promotions, string WorkspaceName);
public sealed record UpdateEmailCampaignPreferenceRequest(bool Promotions);

/// <summary>What the public unsubscribe page shows for a link.</summary>
public sealed record EmailUnsubscribeResponse(string WorkspaceName, string Email, bool Unsubscribed);
public sealed record EmailUnsubscribeRequest(string Token, bool Unsubscribe = true);

/// <summary>Stable codes saved with skipped recipients; the web shows them in the user's language.</summary>
public static class EmailCampaignReasons
{
    public const string OptedOut = "opted_out";
    public const string Cancelled = "cancelled";
    public const string NoLongerMember = "no_longer_member";
}

public static class EmailCampaignErrors
{
    public static readonly AppError NotFound = new("EMAIL_CAMPAIGN_NOT_FOUND", "The campaign was not found.", ErrorType.NotFound);
    public static readonly AppError NotEditable = new("EMAIL_CAMPAIGN_NOT_EDITABLE",
        "Only drafts and scheduled campaigns can be changed. Duplicate it to send it again.", ErrorType.Conflict);
    public static readonly AppError NotCancellable = new("EMAIL_CAMPAIGN_NOT_CANCELLABLE",
        "Only scheduled campaigns and campaigns being sent can be cancelled.", ErrorType.Conflict);
    public static readonly AppError NotSendable = new("EMAIL_CAMPAIGN_NOT_SENDABLE", "This campaign was already sent or cancelled.", ErrorType.Conflict);
    public static readonly AppError Sending = new("EMAIL_CAMPAIGN_SENDING", "Cancel the campaign before deleting it.", ErrorType.Conflict);
    public static readonly AppError NoRecipients = new("EMAIL_CAMPAIGN_NO_RECIPIENTS", "The audience reaches nobody yet.", ErrorType.Validation);
    public static readonly AppError ScheduleInPast = new("EMAIL_CAMPAIGN_SCHEDULE_IN_PAST", "Choose a time in the future.", ErrorType.Validation);
    public static readonly AppError ScheduleTooFar = new("EMAIL_CAMPAIGN_SCHEDULE_TOO_FAR", "Choose a time within a year.", ErrorType.Validation);
    public static readonly AppError NoTenant = new("EMAIL_CAMPAIGN_NO_TENANT", "Choose a workspace first.", ErrorType.Validation);
    public static readonly AppError InvalidLink = new("EMAIL_CAMPAIGN_INVALID_LINK", "This link is not valid.", ErrorType.Validation);
    public static readonly AppError NoEmail = new("EMAIL_CAMPAIGN_NO_EMAIL", "Your account has no email address.", ErrorType.Validation);
    public static readonly AppError TestFailed = new("EMAIL_CAMPAIGN_TEST_FAILED", "The test email could not be sent.", ErrorType.Validation);
    public static readonly AppError TemplateNotFound = new("EMAIL_CAMPAIGN_TEMPLATE_NOT_FOUND",
        "Choose one of the workspace's templates (Email › Templates).", ErrorType.Validation);
    public static readonly AppError TemplateNotPublished = new("EMAIL_CAMPAIGN_TEMPLATE_NOT_PUBLISHED",
        "Publish the template in at least one language before sending it.", ErrorType.Validation);
    public static readonly AppError TemplateInUse = new("EMAIL_CAMPAIGN_TEMPLATE_IN_USE",
        "A scheduled campaign or one being sent uses this template. Cancel it first.", ErrorType.Conflict);

    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
}

public interface IEmailCampaignService
{
    Task<Result<EmailCampaignPageResponse>> ListAsync(Guid tenantId, EmailCampaignQuery query, CancellationToken cancellationToken);
    Task<Result<EmailCampaignResponse>> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken);
    Task<Result<EmailCampaignResponse>> CreateAsync(Guid tenantId, Guid userId, SaveEmailCampaignRequest request, CancellationToken cancellationToken);
    /// <summary>Changes a draft; a scheduled campaign goes back to draft.</summary>
    Task<Result<EmailCampaignResponse>> UpdateAsync(Guid tenantId, Guid userId, Guid id, SaveEmailCampaignRequest request, CancellationToken cancellationToken);
    Task<Result<EmailCampaignAudienceResponse>> CountAudienceAsync(Guid tenantId, EmailCampaignAudienceRequest request, CancellationToken cancellationToken);
    Task<Result<EmailCampaignPreviewResponse>> PreviewAsync(Guid tenantId, Guid userId, EmailCampaignPreviewRequest request, CancellationToken cancellationToken);
    /// <summary>Sends the template to the caller's own address, marked as a test.</summary>
    Task<Result<EmailCampaignPreviewResponse>> SendTestAsync(Guid tenantId, Guid userId, EmailCampaignPreviewRequest request, CancellationToken cancellationToken);
    /// <summary>The workspace's own templates a campaign can choose.</summary>
    Task<Result<IReadOnlyList<EmailCampaignTemplateOption>>> ListTemplatesAsync(Guid tenantId, CancellationToken cancellationToken);
    /// <summary>Starts sending now, or schedules it.</summary>
    Task<Result<EmailCampaignResponse>> SendAsync(Guid tenantId, Guid userId, Guid id, SendEmailCampaignRequest request, CancellationToken cancellationToken);
    Task<Result<EmailCampaignResponse>> CancelAsync(Guid tenantId, Guid userId, Guid id, CancellationToken cancellationToken);
    /// <summary>Members to pick as recipients (at most 20 for a search), and the workspace's departments.</summary>
    Task<Result<IReadOnlyList<EmailCampaignPersonTarget>>> SearchPeopleAsync(Guid tenantId, string? search, CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<EmailCampaignDepartmentTarget>>> ListDepartmentsAsync(Guid tenantId, CancellationToken cancellationToken);
    Task<Result<PagedResult<EmailCampaignRecipientResponse>>> ListRecipientsAsync(Guid tenantId, Guid id, EmailCampaignRecipientQuery query,
        CancellationToken cancellationToken);

    /// <summary>The worker: takes one due campaign and sends one batch. False when nothing is due.</summary>
    Task<bool> RunNextAsync(string owner, CancellationToken cancellationToken);

    Task<Result<EmailCampaignPreferenceResponse>> GetPreferenceAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);
    Task<Result<EmailCampaignPreferenceResponse>> SetPreferenceAsync(Guid tenantId, Guid userId, UpdateEmailCampaignPreferenceRequest request,
        CancellationToken cancellationToken);
    Task<Result<EmailUnsubscribeResponse>> DescribeUnsubscribeAsync(string token, CancellationToken cancellationToken);
    Task<Result<EmailUnsubscribeResponse>> UnsubscribeAsync(EmailUnsubscribeRequest request, CancellationToken cancellationToken);
}

/// <summary>Signed links that let one person opt out of one workspace's promotions without signing in (EC-D1).</summary>
public interface IEmailUnsubscribeTokens
{
    string Create(Guid tenantId, Guid userId);
    (Guid TenantId, Guid UserId)? Read(string? token);
}
