namespace Lumora.Core.Application.Features.Auth.Interfaces;

public interface IUserInvitationDeliveryDispatcher
{
    /// <summary>Hands saved invitations to the email queue; returns how many.</summary>
    Task<int> DispatchPendingAsync(CancellationToken cancellationToken);
}
