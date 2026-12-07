using Lumora.Core.Application.Features.EmailTemplates;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.EmailSettings;

/// <summary>Stable codes saved with failed and skipped emails; the web app shows them in the user's language.</summary>
public static class EmailDeliveryReasons
{
    public const string Suppressed = "suppressed";
    public const string NotConfigured = "not_configured";
    public const string Untranslated = "untranslated";
    public const string RenderFailed = "render_failed";
    public const string Rejected = "recipient_rejected";
    public const string SmtpError = "smtp_error";

    public static readonly IReadOnlyList<string> All = [Suppressed, NotConfigured, Untranslated, RenderFailed, Rejected, SmtpError];
}

public enum EmailDispatchOutcome
{
    Sent,
    Failed,
    Skipped,
    /// <summary>The tenant reached its emails-per-minute limit; nothing was logged, so try again later.</summary>
    RateLimited
}

public sealed record EmailDispatchResult(EmailDispatchOutcome Outcome, string? Reason = null, string? Detail = null);

/// <summary>The tenant reached its emails-per-minute limit. Queue triggers rethrow it so the message is retried.</summary>
public sealed class EmailRateLimitedException(string message) : Exception(message);

public interface IEmailDispatcher
{
    /// <summary>Renders an email from its template and delivers it.</summary>
    Task<EmailDispatchResult> SendAsync(string eventKey, Guid? tenantId, string recipient, IReadOnlyDictionary<string, string> values,
        CancellationToken cancellationToken);

    /// <summary>Delivers an email that is already rendered (test sends from the template editor).</summary>
    Task<EmailDispatchResult> DeliverAsync(string eventKey, Guid? tenantId, string language, string recipient, RenderedEmail email,
        bool isTest, CancellationToken cancellationToken);

    /// <summary>Delivers an email that is already rendered, with the person's unsubscribe address (campaign promotions).</summary>
    Task<EmailDispatchResult> DeliverAsync(string eventKey, Guid? tenantId, string language, string recipient, RenderedEmail email,
        string? listUnsubscribe, bool oneClickUnsubscribe, CancellationToken cancellationToken) =>
        DeliverAsync(eventKey, tenantId, language, recipient, email, isTest: false, cancellationToken);
}

/// <summary>
/// The one way Lumora sends email: applies the tenant's sender, suppression list, sending limit, test mode and
/// translation rule, sends over SMTP and records the result in the delivery log.
/// </summary>
public sealed class EmailDispatcher(
    IEmailTemplateRenderer renderer,
    IEmailSettingsRepository repository,
    ITenantRepository tenants,
    IUnitOfWork unitOfWork,
    IEmailDeliveryService delivery,
    TimeProvider? clock = null) : IEmailDispatcher
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<EmailDispatchResult> SendAsync(string eventKey, Guid? tenantId, string recipient,
        IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var settings = tenantId is Guid id ? await repository.GetSettingsAsync(id, track: false, cancellationToken) : null;
        var rendered = await renderer.RenderWithLanguageAsync(eventKey, tenantId, values, cancellationToken);
        if (!rendered.IsSuccess)
            return await RecordAsync(Delivery(eventKey, tenantId, EmailTemplateCatalog.FallbackLanguage, recipient, eventKey, false),
                EmailDeliveryStatus.Failed, EmailDeliveryReasons.RenderFailed, rendered.Error!.Message, settings, cancellationToken);
        var result = rendered.Value!;
        if (settings is { BlockUntranslated: true } && !result.Translated)
            return await RecordAsync(Delivery(eventKey, tenantId, result.Language, recipient, result.Email.Subject, false),
                EmailDeliveryStatus.Skipped, EmailDeliveryReasons.Untranslated, null, settings, cancellationToken);
        return await DeliverAsync(eventKey, tenantId, result.Language, recipient, result.Email, settings, isTest: false,
            cancellationToken);
    }

    public async Task<EmailDispatchResult> DeliverAsync(string eventKey, Guid? tenantId, string language, string recipient,
        RenderedEmail email, bool isTest, CancellationToken cancellationToken)
    {
        var settings = tenantId is Guid id ? await repository.GetSettingsAsync(id, track: false, cancellationToken) : null;
        return await DeliverAsync(eventKey, tenantId, language, recipient, email, settings, isTest, cancellationToken);
    }

    public async Task<EmailDispatchResult> DeliverAsync(string eventKey, Guid? tenantId, string language, string recipient,
        RenderedEmail email, string? listUnsubscribe, bool oneClickUnsubscribe, CancellationToken cancellationToken)
    {
        var settings = tenantId is Guid id ? await repository.GetSettingsAsync(id, track: false, cancellationToken) : null;
        return await DeliverAsync(eventKey, tenantId, language, recipient, email, settings, isTest: false, cancellationToken,
            listUnsubscribe, oneClickUnsubscribe);
    }

    private async Task<EmailDispatchResult> DeliverAsync(string eventKey, Guid? tenantId, string language, string recipient,
        RenderedEmail email, EmailSettingsEntity? settings, bool isTest, CancellationToken cancellationToken,
        string? listUnsubscribe = null, bool oneClickUnsubscribe = false)
    {
        var address = recipient.Trim();
        var record = Delivery(eventKey, tenantId, language, address, email.Subject, isTest);
        if (tenantId is Guid suppressedIn && await repository.IsSuppressedAsync(suppressedIn, address, cancellationToken))
            return await RecordAsync(record, EmailDeliveryStatus.Skipped, EmailDeliveryReasons.Suppressed, null, settings, cancellationToken);
        if (!delivery.IsConfigured)
            return await RecordAsync(record, EmailDeliveryStatus.Skipped, EmailDeliveryReasons.NotConfigured, null, settings,
                cancellationToken);

        var limit = settings?.MaxPerMinute ?? EmailSettingsEntity.DefaultMaxPerMinute;
        var sentLastMinute = await repository.CountSentSinceAsync(tenantId, _clock.GetUtcNow().UtcDateTime.AddMinutes(-1),
            cancellationToken);
        if (sentLastMinute >= limit)
            return new(EmailDispatchOutcome.RateLimited, null, $"This workspace may send {limit} emails per minute.");

        // Test mode sends real emails to the test address only; test sends from the editor already go where asked.
        var redirected = !isTest && settings is { TestMode: true, TestRecipient: { Length: > 0 } };
        var target = redirected ? settings!.TestRecipient! : address;
        var message = redirected ? email with { Subject = $"[Test mode → {address}] {email.Subject}" } : email;
        record.SentTo = target;
        var tenant = tenantId is Guid tenantKey ? await tenants.GetByIdAsync(tenantKey, cancellationToken) : null;
        try
        {
            // Test mode goes to the test address, so the real person's unsubscribe address is left out.
            var envelope = Envelope(target, settings, tenant);
            if (listUnsubscribe is not null && !redirected)
                envelope = envelope with { ListUnsubscribe = listUnsubscribe, OneClickUnsubscribe = oneClickUnsubscribe };
            await delivery.SendAsync(envelope, message, cancellationToken);
            return await RecordAsync(record, EmailDeliveryStatus.Sent, null, null, settings, cancellationToken);
        }
        catch (EmailRecipientRejectedException rejected)
        {
            // The server refused the address for good: stop sending to it until someone removes it from the list.
            if (tenantId is Guid rejectedIn && !redirected && !await repository.IsSuppressedAsync(rejectedIn, address, cancellationToken))
                await repository.AddSuppressionAsync(new EmailSuppressionEntity
                {
                    TenantId = rejectedIn,
                    Email = address.ToLowerInvariant(),
                    Reason = EmailSuppressionReason.Rejected,
                    Note = Truncate(rejected.Message, EmailSuppressionEntity.MaxNoteLength),
                    CreatedAt = Now
                }, cancellationToken);
            return await RecordAsync(record, EmailDeliveryStatus.Failed, EmailDeliveryReasons.Rejected, rejected.Message, settings,
                cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return await RecordAsync(record, EmailDeliveryStatus.Failed, EmailDeliveryReasons.SmtpError, error.Message, settings,
                cancellationToken);
        }
    }

    /// <summary>The tenant's sender when its domain can be used, else the server's address.</summary>
    internal EmailEnvelope Envelope(string to, EmailSettingsEntity? settings, TenantEntity? tenant)
    {
        var domain = settings?.FromDomain is { } chosen
            ? delivery.SenderDomains.FirstOrDefault(item => string.Equals(item.Domain, chosen, StringComparison.OrdinalIgnoreCase))
            : null;
        var from = domain is not null && !string.IsNullOrWhiteSpace(settings!.FromLocalPart)
            ? $"{settings.FromLocalPart}@{domain.Domain}"
            : null;
        var name = !string.IsNullOrWhiteSpace(settings?.FromName) ? settings!.FromName : tenant?.DisplayName ?? tenant?.Name;
        return new(to, from, name, string.IsNullOrWhiteSpace(settings?.ReplyTo) ? null : settings!.ReplyTo);
    }

    private EmailDeliveryEntity Delivery(string eventKey, Guid? tenantId, string language, string recipient, string subject,
        bool isTest) => new()
        {
            TenantId = tenantId,
            EventKey = Truncate(eventKey, EmailDeliveryEntity.MaxEventKeyLength)!,
            Language = language,
            Recipient = Truncate(recipient.Trim(), EmailSettingsEntity.MaxAddressLength)!,
            Subject = Truncate(subject, EmailDeliveryEntity.MaxSubjectLength)!,
            IsTest = isTest,
            CreatedAt = Now
        };

    private async Task<EmailDispatchResult> RecordAsync(EmailDeliveryEntity record, EmailDeliveryStatus status, string? reason,
        string? detail, EmailSettingsEntity? settings, CancellationToken cancellationToken)
    {
        record.Status = status;
        record.Reason = reason;
        record.Detail = Truncate(detail, EmailDeliveryEntity.MaxDetailLength);
        await repository.AddDeliveryAsync(record, cancellationToken);
        var retention = settings?.RetentionDays ?? EmailSettingsEntity.DefaultRetentionDays;
        await repository.DeleteDeliveriesBeforeAsync(record.TenantId, Now.AddDays(-retention), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new(status switch
        {
            EmailDeliveryStatus.Sent => EmailDispatchOutcome.Sent,
            EmailDeliveryStatus.Failed => EmailDispatchOutcome.Failed,
            _ => EmailDispatchOutcome.Skipped
        }, reason, record.Detail);
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private static string? Truncate(string? value, int length) => value is null || value.Length <= length ? value : value[..length];
}
