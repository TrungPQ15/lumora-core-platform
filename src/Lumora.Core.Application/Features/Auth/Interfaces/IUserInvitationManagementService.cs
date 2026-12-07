using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;

namespace Lumora.Core.Application.Features.Auth.Interfaces;

/// <summary>Lists, resends and revokes the invitations of the current tenant.</summary>
public interface IUserInvitationManagementService
{
    Task<Result<PagedResult<UserInvitationListItemResponse>>> ListAsync(
        Guid tenantId, Guid actorId, UserInvitationListQuery query, CancellationToken cancellationToken);

    /// <summary>Sends a new link to the same email; the previous link stops working.</summary>
    Task<Result<UserInvitationResponse>> ResendAsync(
        Guid tenantId, Guid actorId, Guid invitationId, CancellationToken cancellationToken);

    /// <summary>Deletes an invitation that was not accepted, so its link stops working.</summary>
    Task<Result> RevokeAsync(Guid tenantId, Guid actorId, Guid invitationId, CancellationToken cancellationToken);
}
