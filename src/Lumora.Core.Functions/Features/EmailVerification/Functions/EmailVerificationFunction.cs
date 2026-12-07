using FluentValidation;
using Lumora.Core.Functions.Features.EmailVerification.Services;
using Lumora.Core.Functions.Features.Shared.Constants;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Auth.Messages;
using Microsoft.Azure.Functions.Worker;

namespace Lumora.Core.Functions.Features.EmailVerification.Functions;

public sealed class EmailVerificationFunction(
    IEmailMessageSender emailMessageSender,
    IValidator<EmailVerificationCodeMessage> messageValidator)
{
    [Function(nameof(EmailVerificationFunction))]
    public async Task RunAsync(
        [ServiceBusTrigger(ServiceBusQueueNames.EmailVerification, Connection = ConfigurationKeys.ServiceBusConnection)]
        EmailVerificationCodeMessage message,
        CancellationToken cancellationToken)
    {
        if (message is null)
        {
            throw new ValidationException("The email verification message is required.");
        }

        var validation = await messageValidator.ValidateAsync(message, cancellationToken);
        if (!validation.IsValid)
        {
            throw new ValidationException(validation.Errors);
        }

        await emailMessageSender.SendVerificationCodeAsync(message, cancellationToken);
    }
}
