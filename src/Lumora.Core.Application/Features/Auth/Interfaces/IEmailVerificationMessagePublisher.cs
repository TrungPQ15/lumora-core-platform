namespace Lumora.Core.Application.Services;

public interface IEmailVerificationMessagePublisher
{
    Task PublishAsync(
        string recipientEmail,
        string code,
        DateTime expiresAt,
        CancellationToken cancellationToken,
        string? templateKey = null);
}