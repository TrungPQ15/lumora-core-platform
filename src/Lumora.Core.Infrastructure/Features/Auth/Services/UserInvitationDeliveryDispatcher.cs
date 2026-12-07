using Lumora.Identity.Platform.Abstractions.Interfaces;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Auth.Interfaces;
using Lumora.Core.Application.Features.Auth.Messages;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Infrastructure.Services;

public sealed class UserInvitationDeliveryDispatcher(
    IUserInvitationRepository invitations,
    IIdentitySecretProtector protector,
    IQueueMessagePublisher queue,
    TimeProvider clock) : IUserInvitationDeliveryDispatcher
{
    public async Task<int> DispatchPendingAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var handed = 0;
        foreach (var invitation in await invitations.ListPendingDeliveryAsync(now, cancellationToken))
        {
            var token = protector.Unprotect(invitation.ProtectedToken
                ?? throw new InvalidOperationException("The pending invitation delivery token is missing."));
            // Several messages (and API instances) work the outbox at once: only the one that claims it sends the email.
            if (!await invitations.ClaimDeliveryAsync(invitation.Id, invitation.TokenHash, now, cancellationToken)) continue;
            try
            {
                await queue.PublishAsync(ServiceBusQueueNames.UserInvitations,
                    new UserInvitationEmailMessage(invitation.Id, token), cancellationToken);
            }
            catch
            {
                await invitations.ReleaseDeliveryAsync(invitation.Id, now, CancellationToken.None);
                throw;
            }
            await invitations.MarkQueuedAsync(invitation.Id, invitation.TokenHash,
                clock.GetUtcNow().UtcDateTime, cancellationToken);
            handed++;
        }
        return handed;
    }
}
