using System.Net.Mail;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.EmailTemplates;

/// <summary>Who an email is to and from. Empty sender fields use the server's sender address.</summary>
/// <param name="ListUnsubscribe">Promotions (2026-11-28): the person's unsubscribe address, sent as the List-Unsubscribe header.</param>
/// <param name="OneClickUnsubscribe">The address accepts a POST that unsubscribes at once (List-Unsubscribe-Post).</param>
public sealed record EmailEnvelope(string To, string? FromAddress = null, string? FromName = null, string? ReplyTo = null,
    string? ListUnsubscribe = null, bool OneClickUnsubscribe = false);

/// <summary>A domain the server may send from, with the DNS records it needs.</summary>
public sealed record EmailSenderDomain(string Domain, string? DkimSelector, string? DkimPublicKey, string? SpfInclude);

/// <summary>The mail server refused the recipient for good (for example, the mailbox does not exist).</summary>
public sealed class EmailRecipientRejectedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Sends a rendered email. Not configured (no SMTP host or sender) means nothing can be sent.</summary>
public interface IEmailDeliveryService
{
    bool IsConfigured { get; }
    /// <summary>The server's sender address, used when a tenant has not chosen one.</summary>
    string DefaultFrom { get; }
    IReadOnlyList<EmailSenderDomain> SenderDomains { get; }
    /// <summary>The public address of this API (for images in emails), or null.</summary>
    string? PublicApiBaseUrl { get; }
    /// <summary>The public address of the web app (for links to the Privacy Policy and Terms of Use), or null.</summary>
    string? PublicWebBaseUrl => null;
    /// <summary>Throws <see cref="EmailRecipientRejectedException"/> when the server refuses the recipient for good.</summary>
    Task SendAsync(EmailEnvelope envelope, RenderedEmail email, CancellationToken cancellationToken);
}

public static class EmailTemplateErrors
{
    public static readonly AppError NotFound = new("EMAIL_TEMPLATE_NOT_FOUND", "This email or language does not exist.", ErrorType.NotFound);
    public static readonly AppError Forbidden = new("EMAIL_TEMPLATE_FORBIDDEN", "You cannot change these templates.", ErrorType.Forbidden);
    public static readonly AppError TenantRequired = new("EMAIL_TEMPLATE_TENANT_REQUIRED", "Choose a workspace first.", ErrorType.Validation);
    public static readonly AppError InvalidSubject = new("EMAIL_TEMPLATE_INVALID_SUBJECT", "The subject needs 1 to 200 characters.", ErrorType.Validation);
    public static readonly AppError InvalidPreheader = new("EMAIL_TEMPLATE_INVALID_PREHEADER", "The preheader can have at most 200 characters.", ErrorType.Validation);
    public static readonly AppError InvalidBody = new("EMAIL_TEMPLATE_INVALID_BODY", "The body needs 1 to 100,000 characters.", ErrorType.Validation);
    public static readonly AppError NoDraft = new("EMAIL_TEMPLATE_NO_DRAFT", "There is no draft to publish.", ErrorType.Conflict);
    public static readonly AppError NoOverride = new("EMAIL_TEMPLATE_NO_OVERRIDE", "This workspace uses the default for this language.", ErrorType.Conflict);
    public static readonly AppError InvalidRecipients = new("EMAIL_TEMPLATE_INVALID_RECIPIENTS", "Enter 1 to 5 valid email addresses.", ErrorType.Validation);
    public static readonly AppError RateLimited = new("EMAIL_RATE_LIMITED",
        "This workspace reached its emails-per-minute limit. Try again in a minute.", ErrorType.Conflict);
    public static readonly AppError DeliveryNotConfigured = new("EMAIL_DELIVERY_NOT_CONFIGURED",
        "Email sending is not set up on this server, so the test cannot be sent.", ErrorType.Conflict);
    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
    public static AppError MissingValues(IEnumerable<string> names) => new AppError("EMAIL_TEMPLATE_MISSING_VALUES",
        $"Fill in {string.Join(", ", names.Select(name => $"{{{{{name}}}}}"))} before sending.", ErrorType.Validation).WithValues(("names", string.Join(", ", names.Select(name => $"{{{{{name}}}}}"))));
}

/// <summary>Picks the content an email is sent with: the tenant override, else the default, else the built-in text.</summary>
public static class EmailTemplateResolution
{
    public static EmailTemplateText Inherited(EmailTemplateDefinition definition, IReadOnlyList<EmailTemplateContentEntity> contents,
        string language) =>
        Published(contents.FirstOrDefault(content => content.TenantId is null && content.EventKey == definition.EventKey &&
            content.Language == language)) ?? BuiltIn(definition, language);

    public static EmailTemplateText Effective(EmailTemplateDefinition definition, IReadOnlyList<EmailTemplateContentEntity> contents,
        Guid? tenantId, string language) =>
        (tenantId is null ? null : Published(contents.FirstOrDefault(content => content.TenantId == tenantId &&
            content.EventKey == definition.EventKey && content.Language == language)))
        ?? Inherited(definition, contents, language);

    /// <summary>Whether the email has its own text in the language (an override, a default or built-in text).</summary>
    public static bool HasText(EmailTemplateDefinition definition, IReadOnlyList<EmailTemplateContentEntity> contents,
        Guid? tenantId, string language) =>
        definition.BuiltIn.ContainsKey(language) || contents.Any(content => content.EventKey == definition.EventKey &&
            content.Language == language && content.IsPublished && (content.TenantId is null || content.TenantId == tenantId));

    public static EmailTemplateText BuiltIn(EmailTemplateDefinition definition, string language) =>
        definition.BuiltIn.TryGetValue(language, out var text) ? text : definition.BuiltIn[EmailTemplateCatalog.FallbackLanguage];

    public static EmailTemplateText? Published(EmailTemplateContentEntity? content) =>
        content is { IsPublished: true } ? new(content.PublishedSubject!, content.PublishedPreheader ?? "", content.PublishedBody!) : null;

    public static EmailTemplateText? Draft(EmailTemplateContentEntity? content) =>
        content is { HasDraft: true } ? new(content.DraftSubject ?? "", content.DraftPreheader ?? "", content.DraftBody!) : null;
}

/// <summary>A rendered email with the language it was rendered in; not translated means it fell back to English.</summary>
public sealed record EmailRenderResult(RenderedEmail Email, string Language, bool Translated);

public interface IEmailTemplateRenderer
{
    /// <summary>Renders an email for a tenant (or none) in the tenant's language, falling back to English.</summary>
    Task<Result<RenderedEmail>> RenderAsync(string eventKey, Guid? tenantId, IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken);

    Task<Result<EmailRenderResult>> RenderWithLanguageAsync(string eventKey, Guid? tenantId,
        IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken);
}

public sealed class EmailTemplateRenderer(IEmailTemplateRepository templates, ITenantRepository tenants,
    IEmailLookResolver? look = null) : IEmailTemplateRenderer
{
    public async Task<Result<RenderedEmail>> RenderAsync(string eventKey, Guid? tenantId,
        IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var rendered = await RenderWithLanguageAsync(eventKey, tenantId, values, cancellationToken);
        return rendered.IsSuccess ? Result<RenderedEmail>.Success(rendered.Value!.Email) : Result<RenderedEmail>.Failure(rendered.Error!);
    }

    public async Task<Result<EmailRenderResult>> RenderWithLanguageAsync(string eventKey, Guid? tenantId,
        IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var definition = EmailTemplateCatalog.Find(eventKey);
        if (definition is null) return Result<EmailRenderResult>.Failure(EmailTemplateErrors.NotFound);
        if (EmailTemplateRendering.MissingValues(definition, values) is { Count: > 0 } missing)
            return Result<EmailRenderResult>.Failure(EmailTemplateErrors.MissingValues(missing));
        var tenant = tenantId is Guid id ? await tenants.GetByIdAsync(id, cancellationToken) : null;
        var language = EmailTemplateCatalog.IsLanguage(tenant?.PreferredLanguage) ? tenant!.PreferredLanguage! : EmailTemplateCatalog.FallbackLanguage;
        var contents = await templates.ListAsync(tenant?.Id, cancellationToken);
        var translated = EmailTemplateResolution.HasText(definition, contents, tenant?.Id, language);
        var content = EmailTemplateResolution.Effective(definition, contents, tenant?.Id, language);
        var emailLook = look is null
            ? new EmailLook(null, EmailBranding.Plain(tenant?.DisplayName ?? tenant?.Name ?? "Lumora"))
            : await look.ResolveAsync(tenant, cancellationToken);
        return Result<EmailRenderResult>.Success(new(EmailTemplateRendering.Render(content, values, emailLook, language),
            language, translated));
    }
}

public interface IEmailTemplateService
{
    Task<IReadOnlyList<EmailTemplateListItemResponse>> ListAsync(EmailTemplateScope scope, Guid? tenantId, CancellationToken cancellationToken);
    Task<Result<EmailTemplateDetailResponse>> GetAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey, CancellationToken cancellationToken);
    Task<Result<EmailTemplateDetailResponse>> SaveDraftAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey, string language,
        SaveEmailTemplateDraftRequest request, CancellationToken cancellationToken);
    Task<Result<EmailTemplateDetailResponse>> PublishAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey, string language,
        CancellationToken cancellationToken);
    Task<Result<EmailTemplateDetailResponse>> DiscardDraftAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey, string language,
        CancellationToken cancellationToken);
    Task<Result<EmailTemplateDetailResponse>> RemoveOverrideAsync(Guid? tenantId, string eventKey, string language,
        CancellationToken cancellationToken);
    Task<Result<IReadOnlyList<EmailTemplateVersionResponse>>> ListVersionsAsync(EmailTemplateScope scope, Guid? tenantId,
        string eventKey, string language, CancellationToken cancellationToken);
    Task<Result<EmailTemplateDetailResponse>> RestoreVersionAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        string language, int version, CancellationToken cancellationToken);
    Task<Result<EmailTemplatePreviewResponse>> PreviewAsync(Guid? tenantId, string eventKey, PreviewEmailTemplateRequest request,
        CancellationToken cancellationToken);
    Task<Result<EmailTemplateTestResponse>> SendTestAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        SendEmailTemplateTestRequest request, CancellationToken cancellationToken);
    /// <summary>2026-11-28: translate one language into others with AI and keep the results as drafts.</summary>
    Task<Result<EmailTemplateTranslationResponse>> TranslateAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        TranslateEmailTemplateRequest request, CancellationToken cancellationToken);
    /// <summary>2026-11-28: a new template of the workspace's own, for email campaigns.</summary>
    Task<Result<EmailTemplateListItemResponse>> CreateCustomAsync(Guid? tenantId, SaveCustomEmailTemplateRequest request,
        CancellationToken cancellationToken);
    Task<Result<EmailTemplateListItemResponse>> RenameCustomAsync(Guid? tenantId, string eventKey, SaveCustomEmailTemplateRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Platform defaults (CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS) and a tenant's overrides (CAN_MANAGE_EMAIL_TEMPLATE): a draft
/// per language, publishing with numbered versions, preview with sample data and test sends.
/// </summary>
public sealed class EmailTemplateService(
    IEmailTemplateRepository templates,
    ITenantRepository tenants,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    IEmailDeliveryService? delivery = null,
    IEmailDispatcher? dispatcher = null,
    IEmailLookResolver? look = null,
    Translation.IContentTranslationService? translation = null) : IEmailTemplateService
{
    public const int MaxTestRecipients = 5;

    public async Task<IReadOnlyList<EmailTemplateListItemResponse>> ListAsync(EmailTemplateScope scope, Guid? tenantId,
        CancellationToken cancellationToken)
    {
        var contents = await templates.ListAsync(tenantId, cancellationToken);
        var scoped = contents.Where(content => content.TenantId == ScopeTenant(scope, tenantId)).ToArray();
        var users = await templates.UserEmailsAsync(scoped.SelectMany(content => new[] { content.DraftUpdatedByUserId, content.PublishedByUserId })
            .OfType<Guid>().Distinct().ToArray(), cancellationToken);
        // The workspace's own templates come after Lumora's emails (tenant scope only).
        var customs = scope == EmailTemplateScope.Tenant && tenantId is Guid tenantKey
            ? (await templates.ListCustomAsync(tenantKey, cancellationToken)).Select(EmailCustomTemplates.Definition).ToArray()
            : [];
        return EmailTemplateCatalog.All.Concat(customs).Select(definition =>
        {
            var own = scoped.Where(content => content.EventKey == definition.EventKey).ToArray();
            var latest = own.Select(content => (At: Latest(content), By: content.DraftUpdatedAt >= content.PublishedAt || content.PublishedAt is null
                    ? content.DraftUpdatedByUserId : content.PublishedByUserId))
                .Where(item => item.At is not null).OrderByDescending(item => item.At).FirstOrDefault();
            return new EmailTemplateListItemResponse(definition.EventKey, definition.Name,
                EmailTemplateCatalog.Languages.Select(language =>
                {
                    var content = own.FirstOrDefault(item => item.Language == language);
                    return new EmailTemplateLanguageSummary(language, State(scope, content), content?.PublishedVersion ?? 0,
                        content?.HasDraft ?? false);
                }).ToArray(),
                latest.At, latest.By is Guid by && users.TryGetValue(by, out var email) ? email : null,
                EmailCustomTemplates.TryParse(definition.EventKey, out _));
        }).ToArray();
    }

    public async Task<Result<EmailTemplateDetailResponse>> GetAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        CancellationToken cancellationToken)
    {
        if (scope == EmailTemplateScope.Tenant && tenantId is null)
            return Result<EmailTemplateDetailResponse>.Failure(EmailTemplateErrors.TenantRequired);
        var definition = await FindAsync(scope, tenantId, eventKey, cancellationToken);
        if (definition is null) return Result<EmailTemplateDetailResponse>.Failure(EmailTemplateErrors.NotFound);
        return Result<EmailTemplateDetailResponse>.Success(await DetailAsync(scope, tenantId, definition, cancellationToken));
    }

    public async Task<Result<EmailTemplateDetailResponse>> SaveDraftAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        string language, SaveEmailTemplateDraftRequest request, CancellationToken cancellationToken)
    {
        var (guard, definition) = await GuardAsync(scope, tenantId, eventKey, language, cancellationToken);
        if (guard is not null)
            return Result<EmailTemplateDetailResponse>.Failure(guard);
        if (ValidateContent(definition!, request.Subject, request.Preheader, request.Body) is { } invalid)
            return Result<EmailTemplateDetailResponse>.Failure(invalid);
        var content = await templates.GetAsync(ScopeTenant(scope, tenantId), eventKey, language, cancellationToken);
        if (content is null)
        {
            content = new EmailTemplateContentEntity { TenantId = ScopeTenant(scope, tenantId), EventKey = eventKey, Language = language };
            await templates.AddAsync(content, cancellationToken);
        }
        content.DraftSubject = request.Subject!.Trim();
        content.DraftPreheader = string.IsNullOrWhiteSpace(request.Preheader) ? null : request.Preheader.Trim();
        content.DraftBody = request.Body!;
        content.DraftUpdatedAt = DateTime.UtcNow;
        content.DraftUpdatedByUserId = currentUser.UserId;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailTemplateDetailResponse>.Success(await DetailAsync(scope, tenantId, definition!, cancellationToken));
    }

    public async Task<Result<EmailTemplateDetailResponse>> PublishAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        string language, CancellationToken cancellationToken)
    {
        var (guard, definition) = await GuardAsync(scope, tenantId, eventKey, language, cancellationToken);
        if (guard is not null)
            return Result<EmailTemplateDetailResponse>.Failure(guard);
        var content = await templates.GetAsync(ScopeTenant(scope, tenantId), eventKey, language, cancellationToken);
        if (content is not { HasDraft: true }) return Result<EmailTemplateDetailResponse>.Failure(EmailTemplateErrors.NoDraft);
        // The draft was valid when saved, but the catalog may have changed since.
        if (ValidateContent(definition!, content.DraftSubject, content.DraftPreheader, content.DraftBody) is { } invalid)
            return Result<EmailTemplateDetailResponse>.Failure(invalid);
        var now = DateTime.UtcNow;
        content.PublishedVersion++;
        content.PublishedSubject = content.DraftSubject;
        content.PublishedPreheader = content.DraftPreheader;
        content.PublishedBody = content.DraftBody;
        content.PublishedAt = now;
        content.PublishedByUserId = currentUser.UserId;
        await templates.AddVersionAsync(new EmailTemplateVersionEntity
        {
            ContentId = content.Id,
            Version = content.PublishedVersion,
            Subject = content.PublishedSubject!,
            Preheader = content.PublishedPreheader,
            Body = content.PublishedBody!,
            PublishedAt = now,
            PublishedByUserId = currentUser.UserId
        }, cancellationToken);
        ClearDraft(content);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailTemplateDetailResponse>.Success(await DetailAsync(scope, tenantId, definition!, cancellationToken));
    }

    public async Task<Result<EmailTemplateDetailResponse>> DiscardDraftAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        string language, CancellationToken cancellationToken)
    {
        var (guard, definition) = await GuardAsync(scope, tenantId, eventKey, language, cancellationToken);
        if (guard is not null)
            return Result<EmailTemplateDetailResponse>.Failure(guard);
        var content = await templates.GetAsync(ScopeTenant(scope, tenantId), eventKey, language, cancellationToken);
        if (content is { HasDraft: true })
        {
            ClearDraft(content);
            if (!content.IsPublished) await templates.RemoveAsync(content, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        return Result<EmailTemplateDetailResponse>.Success(await DetailAsync(scope, tenantId, definition!, cancellationToken));
    }

    public async Task<Result<EmailTemplateDetailResponse>> RemoveOverrideAsync(Guid? tenantId, string eventKey, string language,
        CancellationToken cancellationToken)
    {
        var (guard, definition) = await GuardAsync(EmailTemplateScope.Tenant, tenantId, eventKey, language, cancellationToken);
        if (guard is not null)
            return Result<EmailTemplateDetailResponse>.Failure(guard);
        var content = await templates.GetAsync(tenantId, eventKey, language, cancellationToken);
        if (content is null) return Result<EmailTemplateDetailResponse>.Failure(EmailTemplateErrors.NoOverride);
        await templates.RemoveAsync(content, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailTemplateDetailResponse>.Success(await DetailAsync(EmailTemplateScope.Tenant, tenantId, definition!, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<EmailTemplateVersionResponse>>> ListVersionsAsync(EmailTemplateScope scope, Guid? tenantId,
        string eventKey, string language, CancellationToken cancellationToken)
    {
        if (scope == EmailTemplateScope.Tenant && tenantId is null)
            return Result<IReadOnlyList<EmailTemplateVersionResponse>>.Failure(EmailTemplateErrors.TenantRequired);
        if (await FindAsync(scope, tenantId, eventKey, cancellationToken) is null || !EmailTemplateCatalog.IsLanguage(language))
            return Result<IReadOnlyList<EmailTemplateVersionResponse>>.Failure(EmailTemplateErrors.NotFound);
        var content = await templates.GetAsync(ScopeTenant(scope, tenantId), eventKey, language, cancellationToken);
        if (content is null) return Result<IReadOnlyList<EmailTemplateVersionResponse>>.Success([]);
        var versions = await templates.ListVersionsAsync(content.Id, cancellationToken);
        var users = await templates.UserEmailsAsync(versions.Select(version => version.PublishedByUserId).OfType<Guid>().Distinct().ToArray(),
            cancellationToken);
        return Result<IReadOnlyList<EmailTemplateVersionResponse>>.Success(versions.Select(version =>
            new EmailTemplateVersionResponse(version.Version, version.Subject, version.PublishedAt,
                version.PublishedByUserId is Guid by && users.TryGetValue(by, out var email) ? email : null,
                version.Version == content.PublishedVersion)).ToArray());
    }

    public async Task<Result<EmailTemplateDetailResponse>> RestoreVersionAsync(EmailTemplateScope scope, Guid? tenantId,
        string eventKey, string language, int version, CancellationToken cancellationToken)
    {
        var (guard, definition) = await GuardAsync(scope, tenantId, eventKey, language, cancellationToken);
        if (guard is not null)
            return Result<EmailTemplateDetailResponse>.Failure(guard);
        var content = await templates.GetAsync(ScopeTenant(scope, tenantId), eventKey, language, cancellationToken);
        var snapshot = content is null ? null : await templates.GetVersionAsync(content.Id, version, cancellationToken);
        if (content is null || snapshot is null) return Result<EmailTemplateDetailResponse>.Failure(EmailTemplateErrors.NotFound);
        // Restoring puts the old content in the draft; it is sent only after it is published again.
        content.DraftSubject = snapshot.Subject;
        content.DraftPreheader = snapshot.Preheader;
        content.DraftBody = snapshot.Body;
        content.DraftUpdatedAt = DateTime.UtcNow;
        content.DraftUpdatedByUserId = currentUser.UserId;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailTemplateDetailResponse>.Success(await DetailAsync(scope, tenantId, definition!, cancellationToken));
    }

    public async Task<Result<EmailTemplatePreviewResponse>> PreviewAsync(Guid? tenantId, string eventKey,
        PreviewEmailTemplateRequest request, CancellationToken cancellationToken)
    {
        var rendered = await RenderUnsavedAsync(tenantId, eventKey, request.Language, request.Subject, request.Preheader,
            request.Body, request.SampleData, cancellationToken);
        return rendered.IsSuccess
            ? Result<EmailTemplatePreviewResponse>.Success(new(rendered.Value!.Subject, rendered.Value.Html, rendered.Value.Text))
            : Result<EmailTemplatePreviewResponse>.Failure(rendered.Error!);
    }

    public async Task<Result<EmailTemplateTestResponse>> SendTestAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        SendEmailTemplateTestRequest request, CancellationToken cancellationToken)
    {
        if (!CanEdit(scope)) return Result<EmailTemplateTestResponse>.Failure(EmailTemplateErrors.Forbidden);
        var recipients = request.Recipients?.Select(address => address?.Trim() ?? "").Where(address => address.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        if (recipients.Length is 0 or > MaxTestRecipients || !recipients.All(IsEmail))
            return Result<EmailTemplateTestResponse>.Failure(EmailTemplateErrors.InvalidRecipients);
        if (delivery is not { IsConfigured: true }) return Result<EmailTemplateTestResponse>.Failure(EmailTemplateErrors.DeliveryNotConfigured);
        var rendered = await RenderUnsavedAsync(tenantId, eventKey, request.Language, request.Subject, request.Preheader, request.Body,
            request.SampleData, cancellationToken);
        if (!rendered.IsSuccess) return Result<EmailTemplateTestResponse>.Failure(rendered.Error!);
        var email = rendered.Value! with { Subject = $"[Test] {rendered.Value!.Subject}" };
        if (dispatcher is null)
        {
            foreach (var recipient in recipients)
                await delivery.SendAsync(new EmailEnvelope(recipient), email, cancellationToken);
            return Result<EmailTemplateTestResponse>.Success(new(recipients.Length));
        }
        // Through the dispatcher so test sends use the workspace sender, respect the suppression list and are logged.
        int sent = 0, skipped = 0, failed = 0;
        foreach (var recipient in recipients)
        {
            var result = await dispatcher.DeliverAsync(eventKey, tenantId, request.Language!, recipient, email, isTest: true,
                cancellationToken);
            switch (result.Outcome)
            {
                case EmailDispatchOutcome.Sent: sent++; break;
                case EmailDispatchOutcome.Skipped: skipped++; break;
                case EmailDispatchOutcome.RateLimited:
                    return Result<EmailTemplateTestResponse>.Failure(EmailTemplateErrors.RateLimited);
                default: failed++; break;
            }
        }
        return Result<EmailTemplateTestResponse>.Success(new(sent, skipped, failed));
    }

    private async Task<Result<RenderedEmail>> RenderUnsavedAsync(Guid? tenantId, string eventKey, string? language, string? subject,
        string? preheader, string? body, IReadOnlyDictionary<string, string>? sampleData, CancellationToken cancellationToken)
    {
        var definition = await FindAsync(EmailTemplateScope.Tenant, tenantId, eventKey, cancellationToken);
        if (definition is null || !EmailTemplateCatalog.IsLanguage(language)) return Result<RenderedEmail>.Failure(EmailTemplateErrors.NotFound);
        if (ValidateContent(definition, subject, preheader, body) is { } invalid) return Result<RenderedEmail>.Failure(invalid);
        var values = new Dictionary<string, string>(EmailTemplateCatalog.SampleData(definition), StringComparer.Ordinal);
        var tenant = tenantId is Guid id ? await tenants.GetByIdAsync(id, cancellationToken) : null;
        // In a workspace the preview shows its real name; explicit sample data still wins.
        if (tenant is not null && values.ContainsKey("workspace_name")) values["workspace_name"] = tenant.DisplayName ?? tenant.Name;
        var samples = EmailTemplateCatalog.SampleData(definition);
        foreach (var (name, value) in sampleData ?? new Dictionary<string, string>())
        {
            // The untouched sample workspace name gives way to the real one; anything typed by the admin wins.
            if (tenant is not null && name == "workspace_name" && value == samples.GetValueOrDefault(name)) continue;
            if (values.ContainsKey(name) && value is { Length: <= 2000 }) values[name] = value;
        }
        var emailLook = look is not null && tenant is not null
            ? await look.ResolveAsync(tenant, cancellationToken)
            : new EmailLook(look is null ? null : (await look.ResolveAsync(null, cancellationToken)).LayoutHtml,
                EmailBranding.Plain(tenant?.DisplayName ?? tenant?.Name ?? values.GetValueOrDefault("workspace_name") ?? "Lumora"));
        return Result<RenderedEmail>.Success(EmailTemplateRendering.Render(new(subject!.Trim(), preheader?.Trim() ?? "", body!), values,
            emailLook, language!));
    }

    private async Task<EmailTemplateDetailResponse> DetailAsync(EmailTemplateScope scope, Guid? tenantId,
        EmailTemplateDefinition definition, CancellationToken cancellationToken)
    {
        var contents = await templates.ListAsync(tenantId, cancellationToken);
        var scopeTenant = ScopeTenant(scope, tenantId);
        var tenant = tenantId is Guid id ? await tenants.GetByIdAsync(id, cancellationToken) : null;
        var own = contents.Where(content => content.TenantId == scopeTenant && content.EventKey == definition.EventKey).ToArray();
        var users = await templates.UserEmailsAsync(own.SelectMany(content => new[] { content.DraftUpdatedByUserId, content.PublishedByUserId })
            .OfType<Guid>().Distinct().ToArray(), cancellationToken);
        var languages = EmailTemplateCatalog.Languages.Select(language =>
        {
            var content = own.FirstOrDefault(item => item.Language == language);
            var inherited = scope == EmailTemplateScope.Tenant
                ? EmailTemplateResolution.Inherited(definition, contents, language)
                : EmailTemplateResolution.BuiltIn(definition, language);
            var editing = EmailTemplateResolution.Draft(content) ?? EmailTemplateResolution.Published(content) ?? inherited;
            var effective = EmailTemplateResolution.Published(content) ?? inherited;
            var by = content?.DraftUpdatedAt >= content?.PublishedAt || content?.PublishedAt is null
                ? content?.DraftUpdatedByUserId : content?.PublishedByUserId;
            return new EmailTemplateLanguageResponse(language, State(scope, content), content?.PublishedVersion ?? 0,
                content?.HasDraft ?? false, Map(editing), Map(effective), content is null ? null : Latest(content),
                by is Guid user && users.TryGetValue(user, out var email) ? email : null);
        }).ToArray();
        return new(definition.EventKey, definition.Name, scope,
            definition.Variables.Select(variable => new EmailTemplateVariableResponse(variable.Name, variable.Required,
                variable.MustAppear, variable.Sample)).ToArray(),
            languages, tenant?.PreferredLanguage, CanEdit(scope), delivery?.IsConfigured ?? false,
            EmailCustomTemplates.TryParse(definition.EventKey, out _));
    }

    private async Task<(AppError? Error, EmailTemplateDefinition? Definition)> GuardAsync(EmailTemplateScope scope, Guid? tenantId,
        string eventKey, string language, CancellationToken cancellationToken)
    {
        var definition = await FindAsync(scope, tenantId, eventKey, cancellationToken);
        if (definition is null || !EmailTemplateCatalog.IsLanguage(language)) return (EmailTemplateErrors.NotFound, null);
        if (scope == EmailTemplateScope.Tenant && tenantId is null) return (EmailTemplateErrors.TenantRequired, definition);
        return (CanEdit(scope) ? null : EmailTemplateErrors.Forbidden, definition);
    }

    /// <summary>One of Lumora's emails, or (in a workspace) one of the workspace's own templates.</summary>
    private async Task<EmailTemplateDefinition?> FindAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        CancellationToken cancellationToken)
    {
        if (EmailTemplateCatalog.Find(eventKey) is { } builtIn) return builtIn;
        if (scope != EmailTemplateScope.Tenant || tenantId is not Guid tenant || !EmailCustomTemplates.TryParse(eventKey, out var id)) return null;
        return await templates.GetCustomAsync(tenant, id, cancellationToken) is { } custom ? EmailCustomTemplates.Definition(custom) : null;
    }

    public async Task<Result<EmailTemplateListItemResponse>> CreateCustomAsync(Guid? tenantId, SaveCustomEmailTemplateRequest request,
        CancellationToken cancellationToken)
    {
        if (tenantId is not Guid tenant) return Result<EmailTemplateListItemResponse>.Failure(EmailTemplateErrors.TenantRequired);
        if (!CanEdit(EmailTemplateScope.Tenant)) return Result<EmailTemplateListItemResponse>.Failure(EmailTemplateErrors.Forbidden);
        if (CustomNameProblem(request.Name) is { } problem) return Result<EmailTemplateListItemResponse>.Failure(problem);
        var template = new EmailCustomTemplateEntity { TenantId = tenant, Name = request.Name!.Trim(), CreatedByUserId = currentUser.UserId };
        await templates.AddCustomAsync(template, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailTemplateListItemResponse>.Success(CustomItem(template));
    }

    public async Task<Result<EmailTemplateListItemResponse>> RenameCustomAsync(Guid? tenantId, string eventKey, SaveCustomEmailTemplateRequest request,
        CancellationToken cancellationToken)
    {
        if (tenantId is not Guid tenant) return Result<EmailTemplateListItemResponse>.Failure(EmailTemplateErrors.TenantRequired);
        if (!CanEdit(EmailTemplateScope.Tenant)) return Result<EmailTemplateListItemResponse>.Failure(EmailTemplateErrors.Forbidden);
        if (CustomNameProblem(request.Name) is { } problem) return Result<EmailTemplateListItemResponse>.Failure(problem);
        var template = EmailCustomTemplates.TryParse(eventKey, out var id) ? await templates.GetCustomAsync(tenant, id, cancellationToken) : null;
        if (template is null) return Result<EmailTemplateListItemResponse>.Failure(EmailTemplateErrors.NotFound);
        (template.Name, template.UpdatedAt) = (request.Name!.Trim(), DateTime.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailTemplateListItemResponse>.Success(CustomItem(template));
    }

    public async Task<Result<EmailTemplateTranslationResponse>> TranslateAsync(EmailTemplateScope scope, Guid? tenantId, string eventKey,
        TranslateEmailTemplateRequest request, CancellationToken cancellationToken)
    {
        var source = request.SourceLanguage ?? "";
        var (guard, definition) = await GuardAsync(scope, tenantId, eventKey, source, cancellationToken);
        if (guard is not null) return Result<EmailTemplateTranslationResponse>.Failure(guard);
        if (translation is null || tenantId is not Guid tenant || currentUser.UserId is not Guid user ||
            !currentUser.Permissions.Contains(Permissions.Translation.Use, StringComparer.Ordinal))
            return Result<EmailTemplateTranslationResponse>.Failure(EmailTemplateErrors.Forbidden);
        var targets = (request.TargetLanguages ?? []).Where(language => language != source).Distinct().ToArray();
        if (targets.Length == 0 || targets.Any(language => !EmailTemplateCatalog.IsLanguage(language)))
            return Result<EmailTemplateTranslationResponse>.Failure(EmailTemplateErrors.Invalid("EMAIL_TEMPLATE_LANGUAGES_REQUIRED", "Choose the languages to translate into."));

        // The text being edited in the source language: its draft, else what it sends now.
        var contents = await templates.ListAsync(tenantId, cancellationToken);
        var scopeTenant = ScopeTenant(scope, tenantId);
        var own = contents.Where(content => content.TenantId == scopeTenant && content.EventKey == eventKey).ToArray();
        var sourceContent = own.FirstOrDefault(content => content.Language == source);
        var text = EmailTemplateResolution.Draft(sourceContent) ?? EmailTemplateResolution.Published(sourceContent)
            ?? (scope == EmailTemplateScope.Tenant ? EmailTemplateResolution.Inherited(definition!, contents, source) : EmailTemplateResolution.BuiltIn(definition!, source));
        var skipped = request.Replace ? [] : targets.Where(language => own.Any(content => content.Language == language)).ToArray();
        var wanted = targets.Except(skipped).ToArray();
        var translated = new List<string>();
        var failed = new List<string>();
        if (wanted.Length > 0)
        {
            var items = new List<Translation.ContentTranslationItem> { new("subject", text.Subject), new("body", text.Body, Translation.ContentTextFormat.Html) };
            if (!string.IsNullOrWhiteSpace(text.Preheader)) items.Add(new("preheader", text.Preheader));
            var result = await translation.TranslateAsync(tenant, user,
                new(source, wanted, items, $"an email from a workspace to its members (\"{definition!.Name}\")"), cancellationToken);
            if (!result.IsSuccess) return Result<EmailTemplateTranslationResponse>.Failure(result.Error!);
            foreach (var language in result.Value!.Languages)
            {
                var values = language.Items;
                if (!values.TryGetValue("subject", out var subject) || !values.TryGetValue("body", out var body) ||
                    (items.Any(item => item.Key == "preheader") && !values.ContainsKey("preheader")))
                {
                    failed.Add(language.Language);
                    continue;
                }
                var preheader = values.GetValueOrDefault("preheader");
                if (ValidateContent(definition, subject, preheader, body) is not null) { failed.Add(language.Language); continue; }
                var content = await templates.GetAsync(scopeTenant, eventKey, language.Language, cancellationToken);
                if (content is null)
                {
                    content = new EmailTemplateContentEntity { TenantId = scopeTenant, EventKey = eventKey, Language = language.Language };
                    await templates.AddAsync(content, cancellationToken);
                }
                content.DraftSubject = subject.Trim();
                content.DraftPreheader = string.IsNullOrWhiteSpace(preheader) ? null : preheader.Trim();
                content.DraftBody = body;
                content.DraftUpdatedAt = DateTime.UtcNow;
                content.DraftUpdatedByUserId = user;
                translated.Add(language.Language);
            }
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        return Result<EmailTemplateTranslationResponse>.Success(new(await DetailAsync(scope, tenantId, definition!, cancellationToken),
            translated, skipped, failed));
    }

    private static AppError? CustomNameProblem(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Length > EmailCustomTemplateEntity.MaxNameLength
            ? EmailTemplateErrors.Invalid("EMAIL_TEMPLATE_NAME_INVALID", "Give the template a name of 1 to 200 characters.")
            : null;

    private static EmailTemplateListItemResponse CustomItem(EmailCustomTemplateEntity template) =>
        new(EmailCustomTemplates.KeyOf(template.Id), template.Name,
            EmailTemplateCatalog.Languages.Select(language => new EmailTemplateLanguageSummary(language, EmailTemplateLanguageState.Inherited, 0, false)).ToArray(),
            template.UpdatedAt, null, Custom: true);

    private bool CanEdit(EmailTemplateScope scope) => currentUser.Permissions.Contains(
        scope == EmailTemplateScope.Default ? Permissions.EmailTemplate.ManageDefaults : Permissions.EmailTemplate.Manage,
        StringComparer.Ordinal);

    internal static AppError? ValidateContent(EmailTemplateDefinition definition, string? subject, string? preheader, string? body)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Trim().Length > EmailTemplateContentEntity.MaxSubjectLength)
            return EmailTemplateErrors.InvalidSubject;
        if (preheader is { Length: > EmailTemplateContentEntity.MaxPreheaderLength }) return EmailTemplateErrors.InvalidPreheader;
        if (string.IsNullOrWhiteSpace(body) || body.Length > EmailTemplateContentEntity.MaxBodyLength) return EmailTemplateErrors.InvalidBody;
        return EmailTemplateRendering.Problem(definition, subject, preheader, body);
    }

    private static Guid? ScopeTenant(EmailTemplateScope scope, Guid? tenantId) => scope == EmailTemplateScope.Tenant ? tenantId : null;

    private static EmailTemplateLanguageState State(EmailTemplateScope scope, EmailTemplateContentEntity? content) => content switch
    {
        null => scope == EmailTemplateScope.Tenant ? EmailTemplateLanguageState.Inherited : EmailTemplateLanguageState.BuiltIn,
        { IsPublished: true } => EmailTemplateLanguageState.Published,
        _ => EmailTemplateLanguageState.Draft
    };

    private static DateTime? Latest(EmailTemplateContentEntity content) =>
        content.DraftUpdatedAt > content.PublishedAt || content.PublishedAt is null ? content.DraftUpdatedAt : content.PublishedAt;

    private static void ClearDraft(EmailTemplateContentEntity content)
    {
        content.DraftSubject = null;
        content.DraftPreheader = null;
        content.DraftBody = null;
        content.DraftUpdatedAt = null;
        content.DraftUpdatedByUserId = null;
    }

    private static EmailTemplateContentResponse Map(EmailTemplateText text) =>
        new(text.Subject, string.IsNullOrEmpty(text.Preheader) ? null : text.Preheader, text.Body);

    private static bool IsEmail(string value) => value.Length <= 254 && MailAddress.TryCreate(value, out var address) &&
        string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase);
}
