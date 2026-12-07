using Lumora.Core.Application.Features.Auth.Messages;

namespace Lumora.Core.Application.Features.Auth.Interfaces;

/// <summary>Sends the email for one queued invitation; used by the Functions worker and the local transport.</summary>
public interface IUserInvitationEmailService
{
    Task SendAsync(UserInvitationEmailMessage message, CancellationToken cancellationToken);
}
