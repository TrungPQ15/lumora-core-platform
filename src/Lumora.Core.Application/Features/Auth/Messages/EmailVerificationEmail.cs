using System.Globalization;

namespace Lumora.Core.Application.Features.Auth.Messages;

/// <summary>
/// The values of the email-verification template, shared by every sender of the message (the
/// Functions worker and the local in-process handler) so the email reads the same everywhere.
/// </summary>
public static class EmailVerificationEmail
{
    public static IReadOnlyDictionary<string, string> TemplateValues(EmailVerificationCodeMessage message) =>
        new Dictionary<string, string>
        {
            ["code"] = message.Code,
            ["expires_at"] = FormatUtc(message.ExpiresAt),
            ["recipient_email"] = message.RecipientEmail
        };

    /// <summary>The email template the message is sent with.</summary>
    public static string TemplateKey(EmailVerificationCodeMessage message) =>
        message.TemplateKey ?? EmailTemplates.EmailTemplateCatalog.EmailVerification;

    public static string FormatUtc(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);
}
