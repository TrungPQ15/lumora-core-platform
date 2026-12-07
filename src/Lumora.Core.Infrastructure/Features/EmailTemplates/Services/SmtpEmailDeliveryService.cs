using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Lumora.Core.Application.Features.EmailTemplates;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Infrastructure.Features.EmailTemplates.Services;

/// <summary>SMTP settings (section "Email"). Without a host and a sender address nothing is sent.</summary>
public sealed class EmailDeliveryOptions
{
    public const string SectionName = "Email";

    public string SmtpHost { get; set; } = string.Empty;
    public int SmtpPort { get; set; } = 587;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public bool UseSsl { get; set; } = true;
    /// <summary>The public address of the API, so emails can show the workspace logo (for example https://api.example.com).</summary>
    public string? PublicApiBaseUrl { get; set; }
    /// <summary>The public address of the web app, so emails can link to the Privacy Policy and Terms of Use.</summary>
    public string? PublicWebBaseUrl { get; set; }
    /// <summary>Domains tenants may send from; the mail server must be allowed to send for each.</summary>
    public List<EmailSenderDomainOptions> SenderDomains { get; set; } = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(SmtpHost) && !string.IsNullOrWhiteSpace(From);
}

public sealed class EmailSenderDomainOptions
{
    public string Domain { get; set; } = string.Empty;
    /// <summary>The DKIM selector the mail provider signs with, such as "lumora" for lumora._domainkey.</summary>
    public string? DkimSelector { get; set; }
    public string? DkimPublicKey { get; set; }
    /// <summary>The provider's SPF include, such as "spf.mailprovider.com".</summary>
    public string? SpfInclude { get; set; }
}

/// <summary>Sends HTML with a plain-text alternative over SMTP.</summary>
public sealed class SmtpEmailDeliveryService(IOptions<EmailDeliveryOptions> options) : IEmailDeliveryService
{
    private static readonly SmtpStatusCode[] PermanentRecipientErrors =
    [
        SmtpStatusCode.MailboxUnavailable, SmtpStatusCode.MailboxNameNotAllowed, SmtpStatusCode.UserNotLocalTryAlternatePath
    ];

    private readonly EmailDeliveryOptions _options = options.Value;

    public bool IsConfigured => _options.IsConfigured;

    public string DefaultFrom => _options.From;

    public IReadOnlyList<EmailSenderDomain> SenderDomains => _options.SenderDomains
        .Where(domain => !string.IsNullOrWhiteSpace(domain.Domain))
        .Select(domain => new EmailSenderDomain(domain.Domain.Trim().ToLowerInvariant(), Clean(domain.DkimSelector),
            Clean(domain.DkimPublicKey), Clean(domain.SpfInclude)))
        .ToArray();

    public string? PublicApiBaseUrl => Clean(_options.PublicApiBaseUrl);

    public string? PublicWebBaseUrl => Clean(_options.PublicWebBaseUrl);

    public async Task SendAsync(EmailEnvelope envelope, RenderedEmail email, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("Email delivery is not configured.");
        using var client = new SmtpClient(_options.SmtpHost, _options.SmtpPort)
        {
            EnableSsl = _options.UseSsl,
            Credentials = string.IsNullOrEmpty(_options.Username) ? null : new NetworkCredential(_options.Username, _options.Password)
        };
        var from = new MailAddress(envelope.FromAddress ?? _options.From, envelope.FromName ?? string.Empty, Encoding.UTF8);
        using var message = new MailMessage(from, new MailAddress(envelope.To))
        {
            Subject = email.Subject,
            SubjectEncoding = Encoding.UTF8,
            Body = email.Text,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false
        };
        if (envelope.ReplyTo is { } replyTo) message.ReplyToList.Add(new MailAddress(replyTo));
        if (envelope.ListUnsubscribe is { } unsubscribe)
        {
            message.Headers.Add("List-Unsubscribe", $"<{unsubscribe}>");
            if (envelope.OneClickUnsubscribe) message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(email.Html, Encoding.UTF8, MediaTypeNames.Text.Html));
        try
        {
            await client.SendMailAsync(message, cancellationToken);
        }
        catch (SmtpFailedRecipientException rejected) when (PermanentRecipientErrors.Contains(rejected.StatusCode))
        {
            throw new EmailRecipientRejectedException(
                $"The mail server refused {envelope.To} ({(int)rejected.StatusCode}): {rejected.Message}", rejected);
        }
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
