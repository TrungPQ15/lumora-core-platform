using Lumora.Core.Application.Features.Auth.Messages;

namespace Lumora.Core.Functions.Features.EmailVerification.Services;

public interface IEmailMessageSender
{
    Task SendVerificationCodeAsync(
        EmailVerificationCodeMessage message,
        CancellationToken cancellationToken);
}
