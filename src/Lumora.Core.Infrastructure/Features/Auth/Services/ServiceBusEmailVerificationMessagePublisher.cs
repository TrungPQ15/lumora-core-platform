using Lumora.Core.Application.Services;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Infrastructure.Services;

public sealed class ServiceBusEmailVerificationMessagePublisher(
    IQueueMessagePublisher queueMessagePublisher) : IEmailVerificationMessagePublisher
{
    public Task PublishAsync(
        string recipientEmail,
        string code,
        DateTime expiresAt,
        CancellationToken cancellationToken,
        string? templateKey = null)
    {
        return queueMessagePublisher.PublishAsync(
            ServiceBusQueueNames.EmailVerification,
            new EmailVerificationCodeMessage(recipientEmail, code, expiresAt, templateKey),
            cancellationToken);
    }
}