using System.Globalization;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.EmailSettings;

/// <summary>TXT records of a DNS name. A name that does not exist is a success with no records.</summary>
public sealed record DnsTxtResult(bool Succeeded, IReadOnlyList<string> Records, string? Error = null);

public interface IDnsTxtLookup
{
    Task<DnsTxtResult> LookupAsync(string name, CancellationToken cancellationToken);
}

public static class EmailSettingsErrors
{
    public static readonly AppError TenantRequired = new("EMAIL_SETTINGS_TENANT_REQUIRED", "Choose a workspace first.", ErrorType.Validation);
    public static readonly AppError Forbidden = new("EMAIL_SETTINGS_FORBIDDEN", "You cannot change the email settings.", ErrorType.Forbidden);
    public static readonly AppError NotFound = new("EMAIL_SETTINGS_NOT_FOUND", "This item does not exist.", ErrorType.NotFound);
    public static readonly AppError AlreadySuppressed = new("EMAIL_ALREADY_SUPPRESSED", "This address is already on the list.",
        ErrorType.Conflict);
    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
}

public interface IEmailSettingsService
{
    Task<Result<EmailSettingsResponse>> GetAsync(Guid? tenantId, CancellationToken cancellationToken);
    Task<Result<EmailSettingsResponse>> UpdateAsync(Guid? tenantId, UpdateEmailSettingsRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmailSenderDomainResponse>> CheckDomainsAsync(CancellationToken cancellationToken);

    Task<Result<PagedResult<EmailSuppressionResponse>>> ListSuppressionsAsync(Guid? tenantId, string? search, int page, int pageSize,
        CancellationToken cancellationToken);
    Task<Result<EmailSuppressionResponse>> AddSuppressionAsync(Guid? tenantId, AddEmailSuppressionRequest request,
        CancellationToken cancellationToken);
    Task<Result<bool>> RemoveSuppressionAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken);

    Task<EmailLayoutResponse> GetLayoutAsync(CancellationToken cancellationToken);
    Task<Result<EmailLayoutResponse>> SaveLayoutAsync(SaveEmailLayoutRequest request, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmailLayoutVersionResponse>> ListLayoutVersionsAsync(CancellationToken cancellationToken);
    Task<Result<EmailLayoutResponse>> RestoreLayoutAsync(int version, CancellationToken cancellationToken);
    Task<Result<EmailLayoutPreviewResponse>> PreviewLayoutAsync(Guid? tenantId, PreviewEmailLayoutRequest request,
        CancellationToken cancellationToken);

    Task<Result<PagedResult<EmailDeliveryResponse>>> ListDeliveriesAsync(EmailTemplateScope scope, Guid? tenantId,
        EmailDeliveryFilter filter, int page, int pageSize, CancellationToken cancellationToken);
    Task<Result<EmailDeliveryStatsResponse>> DeliveryStatsAsync(EmailTemplateScope scope, Guid? tenantId, EmailDeliveryFilter filter,
        CancellationToken cancellationToken);
    Task<Result<string>> ExportDeliveriesAsync(EmailTemplateScope scope, Guid? tenantId, EmailDeliveryFilter filter,
        CancellationToken cancellationToken);
}

/// <summary>
/// A tenant's email settings (CAN_VIEW_EMAIL_TEMPLATE to read, CAN_MANAGE_EMAIL_TEMPLATE to change), the platform layout
/// (CAN_MANAGE_EMAIL_TEMPLATE_DEFAULTS) and the delivery log.
/// </summary>
public sealed partial class EmailSettingsService(
    IEmailSettingsRepository repository,
    IEmailTemplateRepository templates,
    ITenantRepository tenants,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    IEmailDeliveryService delivery,
    IDnsTxtLookup dns,
    TimeProvider? clock = null) : IEmailSettingsService
{
    public const int MaxPageSize = 100;
    public const int MaxExportRows = 10_000;
    public const string DmarcValue = "v=DMARC1; p=quarantine; adkim=r; aspf=r";
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+(\.[A-Za-z0-9!#$%&'*+/=?^_`{|}~-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalPart();

    public async Task<Result<EmailSettingsResponse>> GetAsync(Guid? tenantId, CancellationToken cancellationToken)
    {
        if (tenantId is not Guid id) return Result<EmailSettingsResponse>.Failure(EmailSettingsErrors.TenantRequired);
        var tenant = await tenants.GetByIdAsync(id, cancellationToken);
        if (tenant is null) return Result<EmailSettingsResponse>.Failure(EmailSettingsErrors.TenantRequired);
        var settings = await repository.GetSettingsAsync(id, track: false, cancellationToken);
        return Result<EmailSettingsResponse>.Success(Map(tenant, settings));
    }

    public async Task<Result<EmailSettingsResponse>> UpdateAsync(Guid? tenantId, UpdateEmailSettingsRequest request,
        CancellationToken cancellationToken)
    {
        if (tenantId is not Guid id) return Result<EmailSettingsResponse>.Failure(EmailSettingsErrors.TenantRequired);
        if (!Can(Permissions.EmailTemplate.Manage)) return Result<EmailSettingsResponse>.Failure(EmailSettingsErrors.Forbidden);
        var tenant = await tenants.GetByIdAsync(id, cancellationToken);
        if (tenant is null) return Result<EmailSettingsResponse>.Failure(EmailSettingsErrors.TenantRequired);
        if (Validate(request) is { } problem) return Result<EmailSettingsResponse>.Failure(problem);

        var settings = await repository.GetSettingsAsync(id, track: true, cancellationToken);
        if (settings is null)
        {
            settings = new EmailSettingsEntity { TenantId = id };
            await repository.AddSettingsAsync(settings, cancellationToken);
        }
        var domain = Clean(request.FromDomain);
        var localPart = Clean(request.FromLocalPart);
        settings.FromName = Clean(request.FromName);
        settings.FromDomain = domain is null || localPart is null ? null : SenderDomain(domain)!.Domain;
        settings.FromLocalPart = settings.FromDomain is null ? null : localPart;
        settings.ReplyTo = Clean(request.ReplyTo);
        settings.ShowLogo = request.ShowLogo;
        // The brand colour is stored as "none chosen" so that a later change of the default reaches this workspace too.
        settings.AccentColor = Clean(request.AccentColor)?.ToLowerInvariant() is { } accent && accent != EmailLayouts.DefaultAccentColor
            ? accent
            : null;
        settings.SupportEmail = Clean(request.SupportEmail);
        settings.FooterText = Clean(request.FooterText);
        settings.RetentionDays = request.RetentionDays;
        settings.MaxPerMinute = request.MaxPerMinute;
        settings.TestMode = request.TestMode;
        settings.TestRecipient = Clean(request.TestRecipient);
        settings.BlockUntranslated = request.BlockUntranslated;
        settings.UpdatedAt = Now;
        settings.UpdatedByUserId = currentUser.UserId;
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<EmailSettingsResponse>.Success(Map(tenant, settings));
    }

    public async Task<IReadOnlyList<EmailSenderDomainResponse>> CheckDomainsAsync(CancellationToken cancellationToken)
    {
        var results = new List<EmailSenderDomainResponse>();
        foreach (var domain in delivery.SenderDomains)
        {
            var records = new List<EmailDnsRecordResponse>
            {
                await CheckAsync("SPF", domain.Domain, Spf(domain), found =>
                    found.Where(value => value.StartsWith("v=spf1", StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } spf
                        ? domain.SpfInclude is null || spf.Any(value => value.Contains($"include:{domain.SpfInclude}", StringComparison.OrdinalIgnoreCase))
                            ? EmailDnsRecordStatus.Verified
                            : EmailDnsRecordStatus.Mismatch
                        : EmailDnsRecordStatus.Missing, cancellationToken)
            };
            if (string.IsNullOrWhiteSpace(domain.DkimSelector))
                records.Add(new("DKIM", "TXT", $"<selector>._domainkey.{domain.Domain}", "v=DKIM1; k=rsa; p=…",
                    EmailDnsRecordStatus.NotConfigured, []));
            else
                records.Add(await CheckAsync("DKIM", $"{domain.DkimSelector}._domainkey.{domain.Domain}",
                    $"v=DKIM1; k=rsa; p={domain.DkimPublicKey ?? "…"}", found =>
                        found.Where(value => value.StartsWith("v=DKIM1", StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: > 0 } dkim
                            ? domain.DkimPublicKey is null || dkim.Any(value => Compact(value).Contains($"p={Compact(domain.DkimPublicKey)}", StringComparison.Ordinal))
                                ? EmailDnsRecordStatus.Verified
                                : EmailDnsRecordStatus.Mismatch
                            : EmailDnsRecordStatus.Missing, cancellationToken));
            records.Add(await CheckAsync("DMARC", $"_dmarc.{domain.Domain}", DmarcValue, found =>
                found.Any(value => value.StartsWith("v=DMARC1", StringComparison.OrdinalIgnoreCase))
                    ? EmailDnsRecordStatus.Verified
                    : EmailDnsRecordStatus.Missing, cancellationToken));
            results.Add(new(domain.Domain, records.All(record => record.Status == EmailDnsRecordStatus.Verified), records, Now));
        }
        return results;
    }

    public async Task<Result<PagedResult<EmailSuppressionResponse>>> ListSuppressionsAsync(Guid? tenantId, string? search, int page,
        int pageSize, CancellationToken cancellationToken)
    {
        if (tenantId is not Guid id) return Result<PagedResult<EmailSuppressionResponse>>.Failure(EmailSettingsErrors.TenantRequired);
        var (size, number) = Paging(page, pageSize);
        var (items, total) = await repository.ListSuppressionsAsync(id, search, (number - 1) * size, size, cancellationToken);
        var users = await templates.UserEmailsAsync(items.Select(item => item.CreatedByUserId).OfType<Guid>().Distinct().ToArray(),
            cancellationToken);
        return Result<PagedResult<EmailSuppressionResponse>>.Success(new(items.Select(item => Map(item, users)).ToArray(), number,
            Pages(total, size), size, total));
    }

    public async Task<Result<EmailSuppressionResponse>> AddSuppressionAsync(Guid? tenantId, AddEmailSuppressionRequest request,
        CancellationToken cancellationToken)
    {
        if (tenantId is not Guid id) return Result<EmailSuppressionResponse>.Failure(EmailSettingsErrors.TenantRequired);
        if (!Can(Permissions.EmailTemplate.Manage)) return Result<EmailSuppressionResponse>.Failure(EmailSettingsErrors.Forbidden);
        var email = Clean(request.Email)?.ToLowerInvariant();
        if (email is null || !IsEmail(email)) return Result<EmailSuppressionResponse>.Failure(EmailSettingsErrors.Invalid("EMAIL_SETTINGS_EMAIL_INVALID", "Enter a valid email address."));
        var note = Clean(request.Note);
        if (note is { Length: > EmailSuppressionEntity.MaxNoteLength })
            return Result<EmailSuppressionResponse>.Failure(EmailSettingsErrors.Invalid("EMAIL_SUPPRESSION_NOTE_TOO_LONG", "The note can have at most 500 characters."));
        if (await repository.IsSuppressedAsync(id, email, cancellationToken))
            return Result<EmailSuppressionResponse>.Failure(EmailSettingsErrors.AlreadySuppressed);
        var suppression = new EmailSuppressionEntity
        {
            TenantId = id,
            Email = email,
            Reason = EmailSuppressionReason.Manual,
            Note = note,
            CreatedAt = Now,
            CreatedByUserId = currentUser.UserId
        };
        await repository.AddSuppressionAsync(suppression, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        var users = await templates.UserEmailsAsync(suppression.CreatedByUserId is Guid by ? [by] : [], cancellationToken);
        return Result<EmailSuppressionResponse>.Success(Map(suppression, users));
    }

    public async Task<Result<bool>> RemoveSuppressionAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        if (tenantId is not Guid tenant) return Result<bool>.Failure(EmailSettingsErrors.TenantRequired);
        if (!Can(Permissions.EmailTemplate.Manage)) return Result<bool>.Failure(EmailSettingsErrors.Forbidden);
        var suppression = await repository.GetSuppressionAsync(tenant, id, cancellationToken);
        if (suppression is null) return Result<bool>.Failure(EmailSettingsErrors.NotFound);
        repository.RemoveSuppression(suppression);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<EmailLayoutResponse> GetLayoutAsync(CancellationToken cancellationToken)
    {
        var current = await repository.CurrentLayoutAsync(cancellationToken);
        var users = await templates.UserEmailsAsync(current?.CreatedByUserId is Guid by ? [by] : [], cancellationToken);
        return new(current?.Html ?? EmailLayouts.BuiltIn, current?.Version ?? 0, current?.CreatedAt,
            current?.CreatedByUserId is Guid user && users.TryGetValue(user, out var email) ? email : null,
            EmailLayouts.BuiltIn, EmailLayouts.Slots.Select(slot => new EmailLayoutSlotResponse(slot.Name, slot.Description)).ToArray(),
            Can(Permissions.EmailTemplate.ManageDefaults));
    }

    public async Task<Result<EmailLayoutResponse>> SaveLayoutAsync(SaveEmailLayoutRequest request, CancellationToken cancellationToken)
    {
        if (!Can(Permissions.EmailTemplate.ManageDefaults)) return Result<EmailLayoutResponse>.Failure(EmailSettingsErrors.Forbidden);
        if (EmailLayouts.Problem(request.Html) is { } problem) return Result<EmailLayoutResponse>.Failure(problem);
        var note = Clean(request.Note);
        if (note is { Length: > EmailLayoutVersionEntity.MaxNoteLength })
            return Result<EmailLayoutResponse>.Failure(EmailSettingsErrors.Invalid("EMAIL_LAYOUT_NOTE_TOO_LONG", "The note can have at most 200 characters."));
        await AddLayoutAsync(request.Html!, note, cancellationToken);
        return Result<EmailLayoutResponse>.Success(await GetLayoutAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<EmailLayoutVersionResponse>> ListLayoutVersionsAsync(CancellationToken cancellationToken)
    {
        var versions = await repository.ListLayoutVersionsAsync(cancellationToken);
        var users = await templates.UserEmailsAsync(versions.Select(version => version.CreatedByUserId).OfType<Guid>().Distinct().ToArray(),
            cancellationToken);
        var current = versions.Count == 0 ? 0 : versions.Max(version => version.Version);
        return versions.Select(version => new EmailLayoutVersionResponse(version.Version, version.Note, version.CreatedAt,
            version.CreatedByUserId is Guid by && users.TryGetValue(by, out var email) ? email : null,
            version.Version == current)).ToArray();
    }

    public async Task<Result<EmailLayoutResponse>> RestoreLayoutAsync(int version, CancellationToken cancellationToken)
    {
        if (!Can(Permissions.EmailTemplate.ManageDefaults)) return Result<EmailLayoutResponse>.Failure(EmailSettingsErrors.Forbidden);
        // Version 0 is the built-in layout.
        var html = version == 0 ? EmailLayouts.BuiltIn : (await repository.GetLayoutVersionAsync(version, cancellationToken))?.Html;
        if (html is null) return Result<EmailLayoutResponse>.Failure(EmailSettingsErrors.NotFound);
        await AddLayoutAsync(html, version == 0 ? "Restored the built-in layout" : $"Restored version {version}", cancellationToken);
        return Result<EmailLayoutResponse>.Success(await GetLayoutAsync(cancellationToken));
    }

    public async Task<Result<EmailLayoutPreviewResponse>> PreviewLayoutAsync(Guid? tenantId, PreviewEmailLayoutRequest request,
        CancellationToken cancellationToken)
    {
        if (EmailLayouts.Problem(request.Html) is { } problem)
            return Result<EmailLayoutPreviewResponse>.Failure(problem);
        var tenant = tenantId is Guid id ? await tenants.GetByIdAsync(id, cancellationToken) : null;
        var settings = tenant is null ? null : await repository.GetSettingsAsync(tenant.Id, track: false, cancellationToken);
        var branding = tenant is null ? EmailBranding.Plain("Lumora") : EmailLookResolver.Branding(tenant, settings, delivery.PublicApiBaseUrl);
        var language = EmailTemplateCatalog.IsLanguage(tenant?.PreferredLanguage) ? tenant!.PreferredLanguage! : EmailTemplateCatalog.FallbackLanguage;
        var (privacyUrl, termsUrl) = EmailLayouts.LegalUrls(delivery.PublicWebBaseUrl, language);
        branding = branding with { PrivacyUrl = privacyUrl, TermsUrl = termsUrl };
        var definition = EmailTemplateCatalog.Find(EmailTemplateCatalog.UserInvited)!;
        var values = new Dictionary<string, string>(EmailTemplateCatalog.SampleData(definition), StringComparer.Ordinal)
        {
            ["workspace_name"] = branding.WorkspaceName
        };
        var email = EmailTemplateRendering.Render(EmailTemplateResolution.BuiltIn(definition, language), values,
            new EmailLook(request.Html, branding), language);
        return Result<EmailLayoutPreviewResponse>.Success(new(email.Subject, email.Html));
    }

    public async Task<Result<PagedResult<EmailDeliveryResponse>>> ListDeliveriesAsync(EmailTemplateScope scope, Guid? tenantId,
        EmailDeliveryFilter filter, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (Scope(scope, tenantId) is { } error) return Result<PagedResult<EmailDeliveryResponse>>.Failure(error);
        var (size, number) = Paging(page, pageSize);
        var (items, total) = await repository.ListDeliveriesAsync(Query(scope, tenantId, filter), (number - 1) * size, size,
            cancellationToken);
        return Result<PagedResult<EmailDeliveryResponse>>.Success(new(items.Select(Map).ToArray(), number, Pages(total, size), size,
            total));
    }

    public async Task<Result<EmailDeliveryStatsResponse>> DeliveryStatsAsync(EmailTemplateScope scope, Guid? tenantId,
        EmailDeliveryFilter filter, CancellationToken cancellationToken)
    {
        if (Scope(scope, tenantId) is { } error) return Result<EmailDeliveryStatsResponse>.Failure(error);
        var counts = await repository.CountDeliveriesAsync(Query(scope, tenantId, filter), cancellationToken);
        var settings = scope == EmailTemplateScope.Tenant && tenantId is Guid id
            ? await repository.GetSettingsAsync(id, track: false, cancellationToken)
            : null;
        return Result<EmailDeliveryStatsResponse>.Success(new(counts.Sent + counts.Failed + counts.Skipped, counts.Sent, counts.Failed,
            counts.Skipped, settings?.RetentionDays ?? EmailSettingsEntity.DefaultRetentionDays));
    }

    public async Task<Result<string>> ExportDeliveriesAsync(EmailTemplateScope scope, Guid? tenantId, EmailDeliveryFilter filter,
        CancellationToken cancellationToken)
    {
        if (Scope(scope, tenantId) is { } error) return Result<string>.Failure(error);
        var (items, _) = await repository.ListDeliveriesAsync(Query(scope, tenantId, filter), 0, MaxExportRows, cancellationToken);
        var csv = new StringBuilder("time_utc,status,reason,email,recipient,sent_to,subject,language,test,detail\n");
        foreach (var item in items)
            csv.AppendJoin(',', [
                Csv(item.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)), Csv(item.Status.ToString()),
                Csv(item.Reason), Csv(item.EventKey), Csv(item.Recipient), Csv(item.SentTo), Csv(item.Subject), Csv(item.Language),
                item.IsTest ? "yes" : "no", Csv(item.Detail)
            ]).Append('\n');
        return Result<string>.Success(csv.ToString());
    }

    private async Task AddLayoutAsync(string html, string? note, CancellationToken cancellationToken)
    {
        var current = await repository.CurrentLayoutAsync(cancellationToken);
        await repository.AddLayoutVersionAsync(new EmailLayoutVersionEntity
        {
            Version = (current?.Version ?? 0) + 1,
            Html = html,
            Note = note,
            CreatedAt = Now,
            CreatedByUserId = currentUser.UserId
        }, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private async Task<EmailDnsRecordResponse> CheckAsync(string kind, string host, string expected,
        Func<IReadOnlyList<string>, EmailDnsRecordStatus> judge, CancellationToken cancellationToken)
    {
        var result = await dns.LookupAsync(host, cancellationToken);
        return result.Succeeded
            ? new(kind, "TXT", host, expected, judge(result.Records), result.Records)
            : new(kind, "TXT", host, expected, EmailDnsRecordStatus.LookupFailed, []);
    }

    private EmailSettingsResponse Map(TenantEntity tenant, EmailSettingsEntity? settings)
    {
        var domain = settings?.FromDomain is { } chosen ? SenderDomain(chosen) : null;
        var from = domain is not null && settings?.FromLocalPart is { } local ? $"{local}@{domain.Domain}" : delivery.DefaultFrom;
        return new(settings?.FromName, settings?.FromLocalPart, settings?.FromDomain, settings?.ReplyTo, from, delivery.DefaultFrom,
            delivery.SenderDomains.Select(item => item.Domain).ToArray(), settings?.ShowLogo ?? true,
            BrandingImages.TenantLogoUrl(tenant.Id, tenant.LogoBlobName),
            EmailLayouts.AccentOrDefault(settings?.AccentColor),
            settings?.SupportEmail, settings?.FooterText, settings?.RetentionDays ?? EmailSettingsEntity.DefaultRetentionDays,
            settings?.MaxPerMinute ?? EmailSettingsEntity.DefaultMaxPerMinute, settings?.TestMode ?? false, settings?.TestRecipient,
            settings?.BlockUntranslated ?? false, delivery.IsConfigured, Can(Permissions.EmailTemplate.Manage), settings?.UpdatedAt);
    }

    private AppError? Validate(UpdateEmailSettingsRequest request)
    {
        if (Clean(request.FromName) is { Length: > EmailSettingsEntity.MaxFromNameLength }) return AppError.Validation("EMAIL_SETTINGS_SENDER_NAME_TOO_LONG", "The sender name can have at most 100 characters.");
        var local = Clean(request.FromLocalPart);
        var domain = Clean(request.FromDomain);
        if ((local is null) != (domain is null)) return AppError.Validation("EMAIL_SETTINGS_SENDER_ADDRESS_INCOMPLETE", "Enter both parts of the sender address, or neither.");
        if (local is not null && (local.Length > EmailSettingsEntity.MaxLocalPartLength || !LocalPart().IsMatch(local)))
            return AppError.Validation("EMAIL_SETTINGS_LOCAL_PART_INVALID", "The part before @ can use letters, digits, dots and - _ + only.");
        if (domain is not null && SenderDomain(domain) is null) return AppError.Validation("EMAIL_SETTINGS_SENDER_DOMAIN_INVALID", "Choose one of the sender domains this server can use.");
        if (!OptionalEmail(request.ReplyTo)) return AppError.Validation("EMAIL_SETTINGS_REPLY_TO_INVALID", "Enter a valid reply-to address.");
        if (!OptionalEmail(request.SupportEmail)) return AppError.Validation("EMAIL_SETTINGS_SUPPORT_EMAIL_INVALID", "Enter a valid support address.");
        if (Clean(request.AccentColor) is { } color && !EmailLayouts.IsColor(color)) return AppError.Validation("EMAIL_SETTINGS_ACCENT_COLOR_INVALID", "Enter the accent colour as #rrggbb.");
        if (Clean(request.FooterText) is { Length: > EmailSettingsEntity.MaxFooterLength }) return AppError.Validation("EMAIL_SETTINGS_FOOTER_TOO_LONG", "The footer can have at most 500 characters.");
        if (request.RetentionDays is < EmailSettingsEntity.MinRetentionDays or > EmailSettingsEntity.MaxRetentionDays)
            return AppError.Validation("EMAIL_SETTINGS_RETENTION_INVALID", "Keep the log for 7 to 730 days.");
        if (request.MaxPerMinute is < 1 or > EmailSettingsEntity.MaxMaxPerMinute) return AppError.Validation("EMAIL_SETTINGS_RATE_INVALID", "Allow 1 to 1,000 emails per minute.");
        if (!OptionalEmail(request.TestRecipient)) return AppError.Validation("EMAIL_SETTINGS_TEST_ADDRESS_INVALID", "Enter a valid test address.");
        if (request.TestMode && Clean(request.TestRecipient) is null) return AppError.Validation("EMAIL_SETTINGS_TEST_ADDRESS_REQUIRED", "Test mode needs an address to send every email to.");
        return null;
    }

    private EmailSenderDomain? SenderDomain(string domain) =>
        delivery.SenderDomains.FirstOrDefault(item => string.Equals(item.Domain, domain.Trim(), StringComparison.OrdinalIgnoreCase));

    private AppError? Scope(EmailTemplateScope scope, Guid? tenantId)
    {
        if (scope == EmailTemplateScope.Default) return Can(Permissions.EmailTemplate.ManageDefaults) ? null : EmailSettingsErrors.Forbidden;
        return tenantId is null ? EmailSettingsErrors.TenantRequired : null;
    }

    private static EmailDeliveryQuery Query(EmailTemplateScope scope, Guid? tenantId, EmailDeliveryFilter filter) =>
        new(scope == EmailTemplateScope.Default ? null : tenantId, filter.Status, Clean(filter.EventKey), Clean(filter.Search),
            filter.From, filter.To);

    private bool Can(string permission) => currentUser.Permissions.Contains(permission, StringComparer.Ordinal);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private static EmailDeliveryResponse Map(EmailDeliveryEntity item) => new(item.Id, item.EventKey, item.Language, item.Recipient,
        item.SentTo, item.Subject, item.Status, item.Reason, item.Detail, item.IsTest, item.CreatedAt);

    private static EmailSuppressionResponse Map(EmailSuppressionEntity item, IReadOnlyDictionary<Guid, string> users) =>
        new(item.Id, item.Email, item.Reason, item.Note, item.CreatedAt,
            item.CreatedByUserId is Guid by && users.TryGetValue(by, out var email) ? email : null);

    private static (int Size, int Number) Paging(int page, int pageSize) =>
        (Math.Clamp(pageSize <= 0 ? 20 : pageSize, 1, MaxPageSize), Math.Max(page, 1));

    private static int Pages(int total, int size) => total == 0 ? 0 : (total + size - 1) / size;

    private static string Spf(EmailSenderDomain domain) =>
        domain.SpfInclude is { Length: > 0 } include ? $"v=spf1 include:{include} ~all" : "v=spf1 mx ~all";

    private static string Compact(string value) => string.Concat(value.Where(character => !char.IsWhiteSpace(character)));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool OptionalEmail(string? value) => Clean(value) is not { } email || IsEmail(email);

    private static bool IsEmail(string value) => value.Length <= EmailSettingsEntity.MaxAddressLength &&
        MailAddress.TryCreate(value, out var address) && string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase);

    /// <summary>Quotes a CSV field and neutralises spreadsheet formulas.</summary>
    public static string Csv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
