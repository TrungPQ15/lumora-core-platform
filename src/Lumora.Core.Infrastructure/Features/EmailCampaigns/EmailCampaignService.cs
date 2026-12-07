using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Features.EmailCampaigns;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Features.Notifications.Services;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.EmailCampaigns;

/// <summary>
/// Email campaigns (2026-11-28, Core docs/email-campaigns-plan.md). Every email goes through <see cref="IEmailDispatcher"/>,
/// so the workspace's sender, suppression list, test mode, per-minute limit and delivery log apply as for any email.
/// </summary>
public sealed class EmailCampaignService(
    CoreDbContext db,
    IEmailDispatcher dispatcher,
    IEmailLookResolver looks,
    IEmailDeliveryService delivery,
    IEmailUnsubscribeTokens tokens,
    IAuditLogWriter audit,
    ILogger<EmailCampaignService> logger,
    TimeProvider? clock = null) : IEmailCampaignService
{
    public const string EventKey = "campaign";
    public const int BatchSize = 25;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RateLimitPause = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private IQueryable<EmailCampaignEntity> Campaigns(Guid tenantId) =>
        db.Set<EmailCampaignEntity>().Where(campaign => campaign.TenantId == tenantId && campaign.DeletedAt == null);

    // ---- Campaigns ----

    public async Task<Result<EmailCampaignPageResponse>> ListAsync(Guid tenantId, EmailCampaignQuery query, CancellationToken cancellationToken)
    {
        var all = Campaigns(tenantId).AsNoTracking();
        var counts = await all.GroupBy(campaign => campaign.Status).Select(group => new { group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);
        var rows = all;
        if (query.Status is { } status) rows = rows.Where(campaign => campaign.Status == status);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLower();
            rows = rows.Where(campaign => campaign.Name.ToLower().Contains(term));
        }
        var (page, size) = Paging(query.Page, query.PageSize);
        var total = await rows.CountAsync(cancellationToken);
        var items = await rows.OrderByDescending(campaign => campaign.UpdatedAt).Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        var templates = await TemplateInfoAsync(tenantId, items.Select(campaign => campaign.TemplateKey), cancellationToken);
        var data = items.Select(campaign => new EmailCampaignSummaryResponse(campaign.Id, campaign.Name, campaign.Kind,
            templates.GetValueOrDefault(campaign.TemplateKey).Name, templates.GetValueOrDefault(campaign.TemplateKey).Subject, campaign.Status, campaign.EveryoneInWorkspace, campaign.DepartmentIds.Count, campaign.UserIds.Count, campaign.ScheduledAt,
            campaign.CompletedAt, Counts(campaign), campaign.UpdatedAt)).ToArray();
        var statusCounts = Enum.GetValues<EmailCampaignStatus>().ToDictionary(
            status => status.ToString(), status => counts.FirstOrDefault(item => item.Key == status)?.Count ?? 0);
        return Result<EmailCampaignPageResponse>.Success(new(
            new PagedResult<EmailCampaignSummaryResponse>(data, page, Math.Max(1, (int)Math.Ceiling(total / (double)size)), size, total), statusCounts));
    }

    public async Task<Result<EmailCampaignResponse>> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        await Campaigns(tenantId).AsNoTracking().FirstOrDefaultAsync(campaign => campaign.Id == id, cancellationToken) is { } campaign
            ? Result<EmailCampaignResponse>.Success(await ResponseAsync(campaign, cancellationToken))
            : Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotFound);

    public async Task<Result<EmailCampaignResponse>> CreateAsync(Guid tenantId, Guid userId, SaveEmailCampaignRequest request,
        CancellationToken cancellationToken)
    {
        if (await ProblemAsync(tenantId, request, cancellationToken) is { } problem) return Result<EmailCampaignResponse>.Failure(problem);
        var campaign = new EmailCampaignEntity { TenantId = tenantId, CreatedByUserId = userId, CreatedAt = Now };
        Apply(campaign, request, userId);
        db.Add(campaign);
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.EmailCampaignCreated, campaign);
        return Result<EmailCampaignResponse>.Success(await ResponseAsync(campaign, cancellationToken));
    }

    public async Task<Result<EmailCampaignResponse>> UpdateAsync(Guid tenantId, Guid userId, Guid id, SaveEmailCampaignRequest request,
        CancellationToken cancellationToken)
    {
        var campaign = await Campaigns(tenantId).AsTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (campaign is null) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotFound);
        if (campaign.Status is not (EmailCampaignStatus.Draft or EmailCampaignStatus.Scheduled))
            return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotEditable);
        if (await ProblemAsync(tenantId, request, cancellationToken) is { } problem) return Result<EmailCampaignResponse>.Failure(problem);
        Apply(campaign, request, userId);
        // EC-D5: a changed scheduled campaign goes back to draft, so nothing goes out that was not looked at again.
        if (campaign.Status == EmailCampaignStatus.Scheduled) (campaign.Status, campaign.ScheduledAt) = (EmailCampaignStatus.Draft, null);
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.EmailCampaignUpdated, campaign);
        return Result<EmailCampaignResponse>.Success(await ResponseAsync(campaign, cancellationToken));
    }

    public async Task<Result<EmailCampaignAudienceResponse>> CountAudienceAsync(Guid tenantId, EmailCampaignAudienceRequest request,
        CancellationToken cancellationToken)
    {
        var people = await AudienceAsync(tenantId, request.EveryoneInWorkspace, request.DepartmentIds ?? [], request.UserIds ?? [], cancellationToken);
        var optedOut = request.Kind == EmailCampaignKind.Promotion ? (await OptedOutAsync(tenantId, people.Select(person => person.UserId), cancellationToken)).Count : 0;
        return Result<EmailCampaignAudienceResponse>.Success(new(people.Count, optedOut));
    }

    public async Task<Result<EmailCampaignPreviewResponse>> PreviewAsync(Guid tenantId, Guid userId, EmailCampaignPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var rendered = await RenderForAsync(tenantId, userId, request, cancellationToken);
        return rendered.Error is null
            ? Result<EmailCampaignPreviewResponse>.Success(new(rendered.Email!.Subject, rendered.Email.Html, rendered.Language!))
            : Result<EmailCampaignPreviewResponse>.Failure(rendered.Error);
    }

    public async Task<Result<EmailCampaignPreviewResponse>> SendTestAsync(Guid tenantId, Guid userId, EmailCampaignPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var rendered = await RenderForAsync(tenantId, userId, request, cancellationToken);
        if (rendered.Error is not null) return Result<EmailCampaignPreviewResponse>.Failure(rendered.Error);
        if (string.IsNullOrWhiteSpace(rendered.Me?.Email)) return Result<EmailCampaignPreviewResponse>.Failure(EmailCampaignErrors.NoEmail);
        var email = rendered.Email! with { Subject = $"[Test] {rendered.Email!.Subject}" };
        var result = await dispatcher.DeliverAsync(EventKey, tenantId, rendered.Language!, rendered.Me.Email, email, isTest: true, cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.EmailCampaignTestSent, null, new { template = request.TemplateKey, outcome = result.Outcome.ToString() });
        return result.Outcome == EmailDispatchOutcome.Sent
            ? Result<EmailCampaignPreviewResponse>.Success(new(email.Subject, email.Html, rendered.Language!))
            : Result<EmailCampaignPreviewResponse>.Failure(result.Outcome == EmailDispatchOutcome.RateLimited
                ? EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_TEST_RATE_LIMITED",
                    "The workspace reached its emails-per-minute limit. Try again in a minute.")
                : EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_TEST_NOT_SENT",
                    $"The test email was not sent ({result.Reason ?? result.Outcome.ToString()}).",
                    ("reason", result.Reason ?? result.Outcome.ToString())));
    }

    public async Task<Result<IReadOnlyList<EmailCampaignTemplateOption>>> ListTemplatesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, cancellationToken);
        var templates = await db.Set<EmailCustomTemplateEntity>().AsNoTracking()
            .Where(template => template.TenantId == tenantId && template.DeletedAt == null).OrderBy(template => template.Name).ToListAsync(cancellationToken);
        var keys = templates.Select(template => EmailCustomTemplates.KeyOf(template.Id)).ToList();
        var published = await db.Set<EmailTemplateContentEntity>().AsNoTracking()
            .Where(content => content.TenantId == tenantId && keys.Contains(content.EventKey) && content.PublishedVersion > 0).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<EmailCampaignTemplateOption>>.Success(templates.Select(template =>
        {
            var key = EmailCustomTemplates.KeyOf(template.Id);
            var own = published.Where(content => content.EventKey == key).ToList();
            var chosen = Choose(own, tenant?.PreferredLanguage);
            return new EmailCampaignTemplateOption(key, template.Name, chosen?.PublishedSubject,
                own.Select(content => content.Language).OrderBy(language => language).ToArray(),
                own.Select(content => content.PublishedAt ?? template.UpdatedAt).Append(template.UpdatedAt).Max());
        }).ToArray());
    }

    public async Task<Result<EmailCampaignResponse>> SendAsync(Guid tenantId, Guid userId, Guid id, SendEmailCampaignRequest request,
        CancellationToken cancellationToken)
    {
        var campaign = await Campaigns(tenantId).AsTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (campaign is null) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotFound);
        if (campaign.Status is not (EmailCampaignStatus.Draft or EmailCampaignStatus.Scheduled))
            return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotSendable);
        var (_, template, content, _) = await TemplateAsync(tenantId, campaign.TemplateKey, cancellationToken);
        if (template is null) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.TemplateNotFound);
        if (content is null) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.TemplateNotPublished);
        var people = await AudienceAsync(tenantId, campaign.EveryoneInWorkspace, campaign.DepartmentIds, campaign.UserIds, cancellationToken);
        if (people.Count == 0) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NoRecipients);
        campaign.SentByUserId = userId;
        campaign.UpdatedAt = Now;
        if (request.ScheduledAt is { } at)
        {
            var when = DateTime.SpecifyKind(at.Kind == DateTimeKind.Local ? at.ToUniversalTime() : at, DateTimeKind.Utc);
            if (when <= Now.AddMinutes(1)) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.ScheduleInPast);
            if (when > Now.AddYears(1)) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.ScheduleTooFar);
            (campaign.Status, campaign.ScheduledAt) = (EmailCampaignStatus.Scheduled, when);
            await db.SaveChangesAsync(cancellationToken);
            await AuditAsync(tenantId, userId, AuditActions.EmailCampaignScheduled, campaign, new { scheduledAt = when, audience = people.Count });
        }
        else
        {
            campaign.ScheduledAt = null;
            await StartAsync(campaign, people, cancellationToken);
            await AuditAsync(tenantId, userId, AuditActions.EmailCampaignSent, campaign, new { recipients = campaign.RecipientCount });
        }
        return Result<EmailCampaignResponse>.Success(await ResponseAsync(campaign, cancellationToken));
    }

    public async Task<Result<EmailCampaignResponse>> CancelAsync(Guid tenantId, Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var campaign = await Campaigns(tenantId).AsTracking().FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (campaign is null) return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotFound);
        if (campaign.Status is not (EmailCampaignStatus.Scheduled or EmailCampaignStatus.Sending))
            return Result<EmailCampaignResponse>.Failure(EmailCampaignErrors.NotCancellable);
        var waiting = await db.Set<EmailCampaignRecipientEntity>().AsTracking()
            .Where(recipient => recipient.CampaignId == id && recipient.Status == EmailCampaignRecipientStatus.Waiting).ToListAsync(cancellationToken);
        foreach (var recipient in waiting) (recipient.Status, recipient.Reason) = (EmailCampaignRecipientStatus.Skipped, EmailCampaignReasons.Cancelled);
        (campaign.Status, campaign.CancelledAt, campaign.UpdatedAt, campaign.UpdatedByUserId) = (EmailCampaignStatus.Cancelled, Now, Now, userId);
        campaign.SkippedCount += waiting.Count;
        await db.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.EmailCampaignCancelled, campaign, new { notSent = waiting.Count });
        return Result<EmailCampaignResponse>.Success(await ResponseAsync(campaign, cancellationToken));
    }

    public async Task<Result<PagedResult<EmailCampaignRecipientResponse>>> ListRecipientsAsync(Guid tenantId, Guid id,
        EmailCampaignRecipientQuery query, CancellationToken cancellationToken)
    {
        if (!await Campaigns(tenantId).AnyAsync(campaign => campaign.Id == id, cancellationToken))
            return Result<PagedResult<EmailCampaignRecipientResponse>>.Failure(EmailCampaignErrors.NotFound);
        var rows = db.Set<EmailCampaignRecipientEntity>().AsNoTracking().Where(recipient => recipient.CampaignId == id);
        if (query.Status is { } status) rows = rows.Where(recipient => recipient.Status == status);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLower();
            rows = rows.Where(recipient => recipient.Email.ToLower().Contains(term) || (recipient.Name != null && recipient.Name.ToLower().Contains(term)));
        }
        var (page, size) = Paging(query.Page, query.PageSize);
        var total = await rows.CountAsync(cancellationToken);
        var items = await rows.OrderBy(recipient => recipient.Name ?? recipient.Email).ThenBy(recipient => recipient.Email)
            .Skip((page - 1) * size).Take(size)
            .Select(recipient => new EmailCampaignRecipientResponse(recipient.UserId, recipient.Email, recipient.Name, recipient.Status,
                recipient.Reason, recipient.Detail, recipient.SentAt))
            .ToListAsync(cancellationToken);
        return Result<PagedResult<EmailCampaignRecipientResponse>>.Success(
            new(items, page, Math.Max(1, (int)Math.Ceiling(total / (double)size)), size, total));
    }

    public async Task<Result<IReadOnlyList<EmailCampaignPersonTarget>>> SearchPeopleAsync(Guid tenantId, string? search, CancellationToken cancellationToken)
    {
        var members = ActiveMembers(tenantId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            members = members.Where(member => member.User.Email.ToLower().Contains(term) ||
                (member.User.FullName != null && member.User.FullName.ToLower().Contains(term)) ||
                (member.User.FirstName != null && member.User.FirstName.ToLower().Contains(term)) ||
                (member.User.LastName != null && member.User.LastName.ToLower().Contains(term)));
        }
        var rows = await members.OrderBy(member => member.User.Email).Take(20)
            .Select(member => new { member.UserId, member.User.Email, member.User.FullName, member.User.AvatarBlobName }).ToListAsync(cancellationToken);
        return Result<IReadOnlyList<EmailCampaignPersonTarget>>.Success(rows.Select(row =>
            new EmailCampaignPersonTarget(row.UserId, row.Email, row.FullName, BrandingImages.UserAvatarUrl(row.UserId, row.AvatarBlobName))).ToArray());
    }

    public async Task<Result<IReadOnlyList<EmailCampaignDepartmentTarget>>> ListDepartmentsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<EmailCampaignDepartmentTarget>>.Success(await db.Set<DepartmentEntity>().AsNoTracking()
            .Where(department => department.TenantId == tenantId).OrderBy(department => department.Name)
            .Select(department => new EmailCampaignDepartmentTarget(department.Id, department.Name,
                db.Set<DepartmentMemberEntity>().Count(member => member.DepartmentId == department.Id)))
            .ToListAsync(cancellationToken));

    // ---- Sending (EC-D6) ----

    public async Task<bool> RunNextAsync(string owner, CancellationToken cancellationToken)
    {
        var now = Now;
        var candidate = await db.Set<EmailCampaignEntity>().AsNoTracking()
            .Where(campaign => campaign.DeletedAt == null &&
                (campaign.Status == EmailCampaignStatus.Sending || (campaign.Status == EmailCampaignStatus.Scheduled && campaign.ScheduledAt <= now)) &&
                (campaign.NextAttemptAt == null || campaign.NextAttemptAt <= now) &&
                (campaign.LeaseExpiresAt == null || campaign.LeaseExpiresAt < now))
            .OrderBy(campaign => campaign.ScheduledAt ?? campaign.StartedAt)
            .Select(campaign => new { campaign.Id, campaign.LeaseExpiresAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return false;
        if (db.Database.IsRelational())
        {
            var claimed = await db.Set<EmailCampaignEntity>()
                .Where(campaign => campaign.Id == candidate.Id && campaign.LeaseExpiresAt == candidate.LeaseExpiresAt)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(campaign => campaign.LeaseOwner, owner)
                    .SetProperty(campaign => campaign.LeaseExpiresAt, now + Lease), cancellationToken);
            if (claimed == 0) return true;
        }
        var campaign = await db.Set<EmailCampaignEntity>().AsTracking().SingleAsync(item => item.Id == candidate.Id, cancellationToken);
        if (db.Database.IsRelational()) await db.Entry(campaign).ReloadAsync(cancellationToken);
        else (campaign.LeaseOwner, campaign.LeaseExpiresAt) = (owner, now + Lease);

        try
        {
            if (campaign.Status == EmailCampaignStatus.Scheduled)
            {
                var people = await AudienceAsync(campaign.TenantId, campaign.EveryoneInWorkspace, campaign.DepartmentIds, campaign.UserIds, cancellationToken);
                await StartAsync(campaign, people, cancellationToken);
                return true;
            }
            return await SendBatchAsync(campaign, cancellationToken);
        }
        finally
        {
            campaign.LeaseOwner = null;
            campaign.LeaseExpiresAt = null;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    // Fixes the recipient list (EC-D3), skips people who opted out of promotions, and posts announcements to the bell.
    private async Task StartAsync(EmailCampaignEntity campaign, IReadOnlyList<Person> people, CancellationToken cancellationToken)
    {
        var optedOut = campaign.Kind == EmailCampaignKind.Promotion
            ? await OptedOutAsync(campaign.TenantId, people.Select(person => person.UserId), cancellationToken)
            : [];
        foreach (var person in people)
        {
            var skipped = optedOut.Contains(person.UserId);
            db.Add(new EmailCampaignRecipientEntity
            {
                CampaignId = campaign.Id,
                TenantId = campaign.TenantId,
                UserId = person.UserId,
                Email = person.Email,
                Name = Clip(person.FullName, 200),
                Status = skipped ? EmailCampaignRecipientStatus.Skipped : EmailCampaignRecipientStatus.Waiting,
                Reason = skipped ? EmailCampaignReasons.OptedOut : null
            });
        }
        campaign.RecipientCount = people.Count;
        (campaign.SentCount, campaign.FailedCount, campaign.SkippedCount) = (0, 0, optedOut.Count);
        (campaign.Status, campaign.StartedAt, campaign.UpdatedAt, campaign.NextAttemptAt) = (EmailCampaignStatus.Sending, Now, Now, null);
        if (people.Count == optedOut.Count) (campaign.Status, campaign.CompletedAt) = (EmailCampaignStatus.Sent, Now);
        if (campaign is { Kind: EmailCampaignKind.Announcement, AlsoNotify: true }) await NotifyAsync(campaign, people, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<bool> SendBatchAsync(EmailCampaignEntity campaign, CancellationToken cancellationToken)
    {
        // A pause after the per-minute limit is over once the campaign is due again.
        campaign.NextAttemptAt = null;
        var batch = await db.Set<EmailCampaignRecipientEntity>().AsTracking()
            .Where(recipient => recipient.CampaignId == campaign.Id && recipient.Status == EmailCampaignRecipientStatus.Waiting)
            .OrderBy(recipient => recipient.Id).Take(BatchSize).ToListAsync(cancellationToken);
        if (batch.Count > 0)
        {
            var ids = batch.Select(recipient => recipient.UserId).ToList();
            var members = await ActiveMembers(campaign.TenantId).Where(member => ids.Contains(member.UserId))
                .Select(member => new { member.UserId, member.User.FirstName, member.User.FullName, member.User.Email }).ToListAsync(cancellationToken);
            var optedOut = campaign.Kind == EmailCampaignKind.Promotion ? await OptedOutAsync(campaign.TenantId, ids, cancellationToken) : [];
            var (tenant, _, content, language) = await TemplateAsync(campaign.TenantId, campaign.TemplateKey, cancellationToken);
            var look = await looks.ResolveAsync(tenant, cancellationToken);
            foreach (var recipient in batch)
            {
                var member = members.FirstOrDefault(item => item.UserId == recipient.UserId);
                if (member is null) { Skip(recipient, EmailCampaignReasons.NoLongerMember); continue; }
                // Someone may opt out between the start and their turn.
                if (optedOut.Contains(recipient.UserId)) { Skip(recipient, EmailCampaignReasons.OptedOut); continue; }
                string? unsubscribe = null, oneClick = null;
                if (campaign.Kind == EmailCampaignKind.Promotion) (unsubscribe, oneClick) = UnsubscribeUrls(campaign.TenantId, recipient.UserId);
                // The template was deleted or unpublished after sending started.
                if (content is null) { (recipient.Status, recipient.Reason) = (EmailCampaignRecipientStatus.Failed, EmailDeliveryReasons.RenderFailed); continue; }
                var email = EmailCampaignRendering.Render(campaign.Kind, content,
                    EmailCampaignRendering.Values(member.FirstName, member.FullName, member.Email, WorkspaceName(tenant)), look, language, unsubscribe);
                var result = await dispatcher.DeliverAsync(EventKey, campaign.TenantId, language, member.Email, email,
                    oneClick ?? unsubscribe, oneClick is not null, cancellationToken);
                if (result.Outcome == EmailDispatchOutcome.RateLimited)
                {
                    // The per-minute limit: the rest waits a minute; the saved row announces the queue for then.
                    campaign.NextAttemptAt = Now + RateLimitPause;
                    break;
                }
                (recipient.Status, recipient.Reason, recipient.Detail, recipient.SentAt) = result.Outcome switch
                {
                    EmailDispatchOutcome.Sent => (EmailCampaignRecipientStatus.Sent, null, null, Now),
                    EmailDispatchOutcome.Failed => (EmailCampaignRecipientStatus.Failed, result.Reason, Clip(result.Detail, EmailCampaignRecipientEntity.MaxDetailLength), (DateTime?)null),
                    _ => (EmailCampaignRecipientStatus.Skipped, result.Reason, Clip(result.Detail, EmailCampaignRecipientEntity.MaxDetailLength), (DateTime?)null)
                };
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        var counts = await db.Set<EmailCampaignRecipientEntity>().AsNoTracking().Where(recipient => recipient.CampaignId == campaign.Id)
            .GroupBy(recipient => recipient.Status).Select(group => new { group.Key, Count = group.Count() }).ToListAsync(cancellationToken);
        int Count(EmailCampaignRecipientStatus status) => counts.FirstOrDefault(item => item.Key == status)?.Count ?? 0;
        (campaign.SentCount, campaign.FailedCount, campaign.SkippedCount) =
            (Count(EmailCampaignRecipientStatus.Sent), Count(EmailCampaignRecipientStatus.Failed), Count(EmailCampaignRecipientStatus.Skipped));
        // Cancelled meanwhile: keep it cancelled (the cancel already skipped the people still waiting).
        var current = await db.Set<EmailCampaignEntity>().AsNoTracking().Where(item => item.Id == campaign.Id).Select(item => item.Status)
            .FirstAsync(cancellationToken);
        if (current == EmailCampaignStatus.Cancelled) campaign.Status = EmailCampaignStatus.Cancelled;
        else if (Count(EmailCampaignRecipientStatus.Waiting) == 0) (campaign.Status, campaign.CompletedAt) = (EmailCampaignStatus.Sent, Now);
        campaign.UpdatedAt = Now;
        // More to send now; after the limit the saved row announces the queue again in a minute.
        return campaign.Status == EmailCampaignStatus.Sending && campaign.NextAttemptAt is null;

        static void Skip(EmailCampaignRecipientEntity recipient, string reason) =>
            (recipient.Status, recipient.Reason) = (EmailCampaignRecipientStatus.Skipped, reason);
    }

    private async Task NotifyAsync(EmailCampaignEntity campaign, IReadOnlyList<Person> people, CancellationToken cancellationToken)
    {
        var ids = people.Select(person => person.UserId).ToList();
        var muted = await db.NotificationPreference.AsNoTracking().Where(preference => ids.Contains(preference.UserId) && !preference.InAppEnabled)
            .Select(preference => preference.UserId).ToListAsync(cancellationToken);
        var (tenant, _, content, _) = await TemplateAsync(campaign.TenantId, campaign.TemplateKey, cancellationToken);
        if (content is null) return;
        var subject = content.Subject;
        var body = string.IsNullOrWhiteSpace(content.Preheader) ? EmailCampaignRendering.PlainText(content.Body) : content.Preheader.Trim();
        var data = new Dictionary<string, string> { ["kind"] = "announcement" };
        var workspace = WorkspaceName(tenant);
        foreach (var person in people.Where(person => !muted.Contains(person.UserId)))
        {
            var values = EmailCampaignRendering.Values(person.FirstName, person.FullName, person.Email, workspace);
            db.Add(new NotificationEntity
            {
                UserId = person.UserId,
                TenantId = campaign.TenantId,
                Type = NotificationType.System,
                Title = Clip(EmailCampaignRendering.FillText(subject, values), 200)!,
                Body = Clip(EmailCampaignRendering.FillText(body, values), 1000) ?? string.Empty,
                Metadata = NotificationMetadata.Create(string.Empty, data),
                CreatedAt = Now
            });
        }
    }

    // ---- Promotions opt-out (EC-D1) ----

    public async Task<Result<EmailCampaignPreferenceResponse>> GetPreferenceAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, cancellationToken);
        if (tenant is null) return Result<EmailCampaignPreferenceResponse>.Failure(EmailCampaignErrors.NoTenant);
        var optedOut = await db.Set<EmailCampaignOptOutEntity>().AnyAsync(item => item.TenantId == tenantId && item.UserId == userId, cancellationToken);
        return Result<EmailCampaignPreferenceResponse>.Success(new(!optedOut, WorkspaceName(tenant)));
    }

    public async Task<Result<EmailCampaignPreferenceResponse>> SetPreferenceAsync(Guid tenantId, Guid userId,
        UpdateEmailCampaignPreferenceRequest request, CancellationToken cancellationToken)
    {
        if (!await db.Tenant.AnyAsync(item => item.Id == tenantId, cancellationToken))
            return Result<EmailCampaignPreferenceResponse>.Failure(EmailCampaignErrors.NoTenant);
        await SetOptOutAsync(tenantId, userId, !request.Promotions, cancellationToken);
        return await GetPreferenceAsync(tenantId, userId, cancellationToken);
    }

    public async Task<Result<EmailUnsubscribeResponse>> DescribeUnsubscribeAsync(string token, CancellationToken cancellationToken)
    {
        if (tokens.Read(token) is not var (tenantId, userId)) return Result<EmailUnsubscribeResponse>.Failure(EmailCampaignErrors.InvalidLink);
        return await UnsubscribeResponseAsync(tenantId, userId, cancellationToken);
    }

    public async Task<Result<EmailUnsubscribeResponse>> UnsubscribeAsync(EmailUnsubscribeRequest request, CancellationToken cancellationToken)
    {
        if (tokens.Read(request.Token) is not var (tenantId, userId)) return Result<EmailUnsubscribeResponse>.Failure(EmailCampaignErrors.InvalidLink);
        if (!await db.User.AnyAsync(user => user.Id == userId, cancellationToken) || !await db.Tenant.AnyAsync(tenant => tenant.Id == tenantId, cancellationToken))
            return Result<EmailUnsubscribeResponse>.Failure(EmailCampaignErrors.InvalidLink);
        await SetOptOutAsync(tenantId, userId, request.Unsubscribe, cancellationToken);
        return await UnsubscribeResponseAsync(tenantId, userId, cancellationToken);
    }

    private async Task<Result<EmailUnsubscribeResponse>> UnsubscribeResponseAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, cancellationToken);
        var user = await db.User.AsNoTracking().FirstOrDefaultAsync(item => item.Id == userId, cancellationToken);
        if (tenant is null || user is null) return Result<EmailUnsubscribeResponse>.Failure(EmailCampaignErrors.InvalidLink);
        var optedOut = await db.Set<EmailCampaignOptOutEntity>().AnyAsync(item => item.TenantId == tenantId && item.UserId == userId, cancellationToken);
        return Result<EmailUnsubscribeResponse>.Success(new(WorkspaceName(tenant), MaskEmail(user.Email), optedOut));
    }

    private async Task SetOptOutAsync(Guid tenantId, Guid userId, bool optOut, CancellationToken cancellationToken)
    {
        var existing = await db.Set<EmailCampaignOptOutEntity>().AsTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.UserId == userId, cancellationToken);
        if (optOut && existing is null) db.Add(new EmailCampaignOptOutEntity { TenantId = tenantId, UserId = userId, CreatedAt = Now });
        else if (!optOut && existing is not null) db.Remove(existing);
        else return;
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The page a person opens from the email, and the one-click address mail apps call (List-Unsubscribe-Post).</summary>
    private (string? Page, string? OneClick) UnsubscribeUrls(Guid tenantId, Guid userId)
    {
        var token = Uri.EscapeDataString(tokens.Create(tenantId, userId));
        var page = Uri.TryCreate(delivery.PublicWebBaseUrl, UriKind.Absolute, out var web) ? new Uri(web, $"/email/unsubscribe?token={token}").AbsoluteUri : null;
        var oneClick = Uri.TryCreate(delivery.PublicApiBaseUrl, UriKind.Absolute, out var api) ? new Uri(api, $"/api/email-unsubscribe/one-click?token={token}").AbsoluteUri : null;
        return (page, oneClick);
    }

    // ---- Audience (EC-D2) ----

    private sealed record Person(Guid UserId, string Email, string? FirstName, string? FullName);

    private IQueryable<TenantUserEntity> ActiveMembers(Guid tenantId) =>
        db.TenantUser.AsNoTracking().Where(member => member.TenantId == tenantId && member.Status == TenantUserStatus.Active &&
            member.User.IsActive && member.User.IsVerified && member.User.DeletedAt == null && member.User.Email != "");

    private async Task<IReadOnlyList<Person>> AudienceAsync(Guid tenantId, bool everyone, IReadOnlyCollection<Guid> departmentIds,
        IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var members = ActiveMembers(tenantId);
        if (!everyone)
        {
            var departments = departmentIds.ToList();
            var people = userIds.ToList();
            if (departments.Count == 0 && people.Count == 0) return [];
            var inDepartments = db.Set<DepartmentMemberEntity>().Where(member => member.TenantId == tenantId && departments.Contains(member.DepartmentId))
                .Select(member => member.UserId);
            members = members.Where(member => people.Contains(member.UserId) || inDepartments.Contains(member.UserId));
        }
        var rows = await members.Select(member => new { member.UserId, member.User.Email, member.User.FirstName, member.User.FullName })
            .ToListAsync(cancellationToken);
        return rows.DistinctBy(row => row.UserId).Select(row => new Person(row.UserId, row.Email, row.FirstName, row.FullName)).ToArray();
    }

    private async Task<HashSet<Guid>> OptedOutAsync(Guid tenantId, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.ToList();
        return (await db.Set<EmailCampaignOptOutEntity>().AsNoTracking().Where(item => item.TenantId == tenantId && ids.Contains(item.UserId))
            .Select(item => item.UserId).ToListAsync(cancellationToken)).ToHashSet();
    }

    // ---- Content ----

    private async Task<AppError?> ProblemAsync(Guid tenantId, SaveEmailCampaignRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Name)) return EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_NAME_REQUIRED", "Give the campaign a name.");
        if (request.Name.Trim().Length > EmailCampaignEntity.MaxNameLength) return EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_NAME_TOO_LONG", "The name can have at most 200 characters.");
        if (!Enum.IsDefined(request.Kind)) return EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_KIND_INVALID", "Choose promotion or announcement.");
        if ((await TemplateAsync(tenantId, request.TemplateKey, cancellationToken)).Template is null) return EmailCampaignErrors.TemplateNotFound;
        var departments = request.DepartmentIds ?? [];
        var people = request.UserIds ?? [];
        if (departments.Count > EmailCampaignEntity.MaxTargets || people.Count > EmailCampaignEntity.MaxTargets)
            return EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_AUDIENCE_TOO_LARGE", "Choose at most 500 departments and 500 people; use Everyone for more.");
        var departmentList = departments.Distinct().ToList();
        if (departmentList.Count > 0 && await db.Set<DepartmentEntity>().CountAsync(department => department.TenantId == tenantId && departmentList.Contains(department.Id), cancellationToken) != departmentList.Count)
            return EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_DEPARTMENT_NOT_FOUND", "A chosen department is not in this workspace.");
        var personList = people.Distinct().ToList();
        if (personList.Count > 0 && await db.TenantUser.CountAsync(member => member.TenantId == tenantId && personList.Contains(member.UserId), cancellationToken) != personList.Count)
            return EmailCampaignErrors.Invalid("EMAIL_CAMPAIGN_PERSON_NOT_MEMBER", "A chosen person is not a member of this workspace.");
        return null;
    }

    private void Apply(EmailCampaignEntity campaign, SaveEmailCampaignRequest request, Guid userId)
    {
        campaign.Name = request.Name.Trim();
        campaign.Kind = request.Kind;
        campaign.TemplateKey = request.TemplateKey.Trim();
        campaign.EveryoneInWorkspace = request.EveryoneInWorkspace;
        campaign.DepartmentIds = request.EveryoneInWorkspace ? [] : (request.DepartmentIds ?? []).Distinct().ToList();
        campaign.UserIds = request.EveryoneInWorkspace ? [] : (request.UserIds ?? []).Distinct().ToList();
        // EC-D1: only announcements go to the bell.
        campaign.AlsoNotify = request.Kind == EmailCampaignKind.Announcement && request.AlsoNotify;
        (campaign.UpdatedAt, campaign.UpdatedByUserId) = (Now, userId);
    }

    // ---- Templates (EC-D4) ----

    /// <summary>
    /// The workspace's own template, and its published content in the workspace's language (else English, else any
    /// published language). Content is null while nothing is published.
    /// </summary>
    private async Task<(TenantEntity? Tenant, EmailCustomTemplateEntity? Template, EmailTemplateText? Content, string Language)> TemplateAsync(
        Guid tenantId, string? key, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.AsNoTracking().FirstOrDefaultAsync(item => item.Id == tenantId, cancellationToken);
        var fallback = EmailTemplateCatalog.IsLanguage(tenant?.PreferredLanguage) ? tenant!.PreferredLanguage! : EmailTemplateCatalog.FallbackLanguage;
        if (!EmailCustomTemplates.TryParse(key, out var id)) return (tenant, null, null, fallback);
        var template = await db.Set<EmailCustomTemplateEntity>().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == id && item.TenantId == tenantId && item.DeletedAt == null, cancellationToken);
        if (template is null) return (tenant, null, null, fallback);
        var published = await db.Set<EmailTemplateContentEntity>().AsNoTracking()
            .Where(content => content.TenantId == tenantId && content.EventKey == key && content.PublishedVersion > 0).ToListAsync(cancellationToken);
        var chosen = Choose(published, tenant?.PreferredLanguage);
        return (tenant, template, EmailTemplateResolution.Published(chosen), chosen?.Language ?? fallback);
    }

    private static EmailTemplateContentEntity? Choose(IReadOnlyCollection<EmailTemplateContentEntity> published, string? language) =>
        published.FirstOrDefault(content => content.Language == language)
        ?? published.FirstOrDefault(content => content.Language == EmailTemplateCatalog.FallbackLanguage)
        ?? published.OrderBy(content => content.Language).FirstOrDefault();

    private async Task<Dictionary<string, (string? Name, string? Subject)>> TemplateInfoAsync(Guid tenantId, IEnumerable<string> keys,
        CancellationToken cancellationToken)
    {
        var info = new Dictionary<string, (string? Name, string? Subject)>(StringComparer.Ordinal);
        foreach (var key in keys.Distinct())
        {
            var (_, template, content, _) = await TemplateAsync(tenantId, key, cancellationToken);
            info[key] = (template?.Name, content?.Subject);
        }
        return info;
    }

    /// <summary>The template as the caller would receive it, for a preview or a test.</summary>
    private async Task<(RenderedEmail? Email, string? Language, UserEntity? Me, AppError? Error)> RenderForAsync(Guid tenantId, Guid userId,
        EmailCampaignPreviewRequest request, CancellationToken cancellationToken)
    {
        var (tenant, template, content, language) = await TemplateAsync(tenantId, request.TemplateKey, cancellationToken);
        if (template is null) return (null, null, null, EmailCampaignErrors.TemplateNotFound);
        if (content is null) return (null, null, null, EmailCampaignErrors.TemplateNotPublished);
        var me = await db.User.AsNoTracking().FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        var look = await looks.ResolveAsync(tenant, cancellationToken);
        var email = EmailCampaignRendering.Render(request.Kind, content,
            EmailCampaignRendering.Values(me?.FirstName, me?.FullName, me?.Email ?? string.Empty, WorkspaceName(tenant)), look, language,
            request.Kind == EmailCampaignKind.Promotion ? "#" : null);
        return (email, language, me, null);
    }

    private async Task<EmailCampaignResponse> ResponseAsync(EmailCampaignEntity campaign, CancellationToken cancellationToken)
    {
        var departmentIds = campaign.DepartmentIds.ToList();
        var departments = departmentIds.Count == 0 ? [] : await db.Set<DepartmentEntity>().AsNoTracking()
            .Where(department => department.TenantId == campaign.TenantId && departmentIds.Contains(department.Id))
            .Select(department => new EmailCampaignDepartmentTarget(department.Id, department.Name,
                db.Set<DepartmentMemberEntity>().Count(member => member.DepartmentId == department.Id)))
            .ToListAsync(cancellationToken);
        var userIds = campaign.UserIds.Concat(new[] { campaign.CreatedByUserId, campaign.SentByUserId }.OfType<Guid>()).Distinct().ToList();
        var users = userIds.Count == 0 ? [] : await db.User.AsNoTracking().Where(user => userIds.Contains(user.Id))
            .Select(user => new EmailCampaignPersonTarget(user.Id, user.Email, user.FullName, user.AvatarBlobName)).ToListAsync(cancellationToken);
        string? NameOf(Guid? id) => users.FirstOrDefault(user => user.Id == id) is { } user ? user.FullName ?? user.Email : null;
        // AvatarUrl holds the blob name until here.
        var people = campaign.UserIds.Select(id => users.FirstOrDefault(user => user.Id == id)).OfType<EmailCampaignPersonTarget>()
            .Select(user => user with { AvatarUrl = BrandingImages.UserAvatarUrl(user.Id, user.AvatarUrl) }).ToArray();
        var (_, template, content, _) = await TemplateAsync(campaign.TenantId, campaign.TemplateKey, cancellationToken);
        return new(campaign.Id, campaign.Name, campaign.Kind, campaign.TemplateKey, template?.Name, content?.Subject, campaign.EveryoneInWorkspace,
            departmentIds.Select(id => departments.FirstOrDefault(department => department.Id == id)).OfType<EmailCampaignDepartmentTarget>().ToArray(),
            people, campaign.AlsoNotify, campaign.Status, campaign.ScheduledAt, campaign.StartedAt, campaign.CompletedAt, campaign.CancelledAt,
            Counts(campaign), NameOf(campaign.CreatedByUserId), campaign.CreatedAt, campaign.UpdatedAt, NameOf(campaign.SentByUserId));
    }

    private static EmailCampaignCounts Counts(EmailCampaignEntity campaign) =>
        new(campaign.RecipientCount, campaign.SentCount, campaign.FailedCount, campaign.SkippedCount,
            Math.Max(0, campaign.RecipientCount - campaign.SentCount - campaign.FailedCount - campaign.SkippedCount));

    private async Task AuditAsync(Guid tenantId, Guid userId, string action, EmailCampaignEntity? campaign, object? extra = null)
    {
        try
        {
            await audit.WriteAsync(new AuditLogEntry(tenantId, userId, action, AuditEntityTypes.EmailCampaign, campaign?.Id, AuditOutcome.Succeeded,
                null, null, null, JsonSerializer.SerializeToDocument(new { name = campaign?.Name, kind = campaign?.Kind.ToString(), details = extra })),
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Email campaign audit {Action} could not be written for {CampaignId}.", action, campaign?.Id);
        }
    }

    private static string WorkspaceName(TenantEntity? tenant) => tenant?.DisplayName ?? tenant?.Name ?? "Lumora";

    private static (int Page, int Size) Paging(int page, int size) => (Math.Max(1, page), Math.Clamp(size, 1, 100));

    private static string? Clip(string? value, int length) => value is null || value.Length <= length ? value : value[..length];

    /// <summary>"j•••@example.com": enough for a person to recognise their address on a public page.</summary>
    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return "•••";
        return $"{email[0]}•••{email[at..]}";
    }
}
