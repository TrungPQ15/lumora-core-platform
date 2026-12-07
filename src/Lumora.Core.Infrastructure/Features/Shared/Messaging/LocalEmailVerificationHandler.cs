using FluentValidation;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Features.EmailTemplates;

namespace Lumora.Core.Infrastructure.Features.Shared.Messaging;

/// <summary>
/// Sends emailed one-time codes (email verification and password reset) in the API process for the local transport, through the same
/// dispatcher as the Functions worker (template, sender, delivery log). Without SMTP settings the
/// dispatcher records the email as skipped. Connection, render and rate-limit failures throw so the
/// local worker retries the message.
/// </summary>
public sealed class LocalEmailVerificationHandler(
    IEmailDispatcher dispatcher,
    IValidator<EmailVerificationCodeMessage> validator) : ILocalQueueMessageHandler
{
    public string QueueName => ServiceBusQueueNames.EmailVerification;

    public async Task HandleAsync(BinaryData body, CancellationToken cancellationToken)
    {
        var message = body.ToObjectFromJson<EmailVerificationCodeMessage>(LocalQueueMessagePublisher.SerializerOptions)
            ?? throw new InvalidOperationException("The email verification message body is empty.");
        await validator.ValidateAndThrowAsync(message, cancellationToken);

        var template = EmailVerificationEmail.TemplateKey(message);
        var result = await dispatcher.SendAsync(
            template, null, message.RecipientEmail,
            EmailVerificationEmail.TemplateValues(message), cancellationToken);
        EmailDispatchFailures.ThrowIfRetryable(result, template);
    }
}
