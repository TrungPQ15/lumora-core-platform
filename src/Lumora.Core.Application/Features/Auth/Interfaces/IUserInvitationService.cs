using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Auth.Interfaces;

public interface IUserInvitationService
{
    Task<Result<UserInvitationResponse>> InviteAsync(Guid tenantId, Guid actorId, InviteUserRequest request, CancellationToken cancellationToken);
    Task<Result<UserInvitationDetailsResponse>> InspectAsync(string token, CancellationToken cancellationToken);
    Task<Result> ValidateSignInAsync(string token, Guid userId, CancellationToken cancellationToken);
    Task<Result<AcceptedUserInvitationResponse>> AcceptAsync(AcceptUserInvitationRequest request, Guid? actorId, CancellationToken cancellationToken);
}
