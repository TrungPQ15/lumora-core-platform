using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;

namespace Lumora.Core.Functions.Features.EmailVerification.Services;

/// <summary>
/// Sends the email through the dispatcher (template, workspace sender and rules, delivery log). A connection problem
/// is rethrown so the queue retries the message; refused, suppressed and skipped emails are final.
/// </summary>
public sealed class SmtpEmailMessageSender(IEmailDispatcher dispatcher) : IEmailMessageSender
{
    public async Task SendVerificationCodeAsync(
        EmailVerificationCodeMessage message,
        CancellationToken cancellationToken)
    {
        // The message names its template: email verification, or password reset (same queue, same values).
        var template = EmailVerificationEmail.TemplateKey(message);
        var result = await dispatcher.SendAsync(template, null, message.RecipientEmail,
            EmailVerificationEmail.TemplateValues(message), cancellationToken);
        EmailDispatchFailures.ThrowIfRetryable(result, template);
    }
}
