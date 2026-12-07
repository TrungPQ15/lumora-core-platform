using FluentValidation;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Functions.Features.Shared.Constants;
using Microsoft.Azure.Functions.Worker;

namespace Lumora.Core.Functions.Features.UserInvitations.Functions;

public sealed class UserInvitationFunction(
    IUserInvitationEmailService invitationEmails,
    IValidator<UserInvitationEmailMessage> validator)
{
    [Function(nameof(UserInvitationFunction))]
    public async Task RunAsync(
        [ServiceBusTrigger(ServiceBusQueueNames.UserInvitations, Connection = ConfigurationKeys.ServiceBusConnection)]
        UserInvitationEmailMessage message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        await validator.ValidateAndThrowAsync(message, cancellationToken);
        await invitationEmails.SendAsync(message, cancellationToken);
    }
}
