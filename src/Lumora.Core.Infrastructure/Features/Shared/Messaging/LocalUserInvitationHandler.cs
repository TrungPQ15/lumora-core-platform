using FluentValidation;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Auth.Messages;

namespace Lumora.Core.Infrastructure.Features.Shared.Messaging;

/// <summary>Sends invitation emails in the API process for the local transport, with the same service as the Functions worker.</summary>
public sealed class LocalUserInvitationHandler(
    IUserInvitationEmailService invitationEmails,
    IValidator<UserInvitationEmailMessage> validator) : ILocalQueueMessageHandler
{
    public string QueueName => ServiceBusQueueNames.UserInvitations;

    public async Task HandleAsync(BinaryData body, CancellationToken cancellationToken)
    {
        var message = body.ToObjectFromJson<UserInvitationEmailMessage>(LocalQueueMessagePublisher.SerializerOptions)
            ?? throw new InvalidOperationException("The invitation message body is empty.");
        await validator.ValidateAndThrowAsync(message, cancellationToken);
        await invitationEmails.SendAsync(message, cancellationToken);
    }
}
