namespace Lumora.Core.Application.DTOs;

/// <summary>Invites an email address to the current tenant using a registered portal origin.</summary>
public sealed record InviteUserRequest(string Email, string PortalOrigin);

/// <summary>Confirms that an invitation and its email delivery request were durably saved.</summary>
public sealed record UserInvitationResponse(string Email, DateTimeOffset ExpiresAt);

/// <summary>Filters the invitation list of the current tenant.</summary>
public sealed record UserInvitationListQuery : PageQuery
{
    public Lumora.Core.Domain.Enums.UserInvitationStatus? Status { get; init; }
}

/// <summary>An invitation as administrators see it. The link itself is never returned.</summary>
/// <param name="SentAt">When the email was handed to the mail service; null while it is still queued.</param>
/// <param name="JoinedAt">When the email became an active member, through this link or otherwise; null when it is not one.</param>
public sealed record UserInvitationListItemResponse(
    Guid Id,
    string Email,
    Lumora.Core.Domain.Enums.UserInvitationStatus Status,
    DateTimeOffset InvitedAt,
    DateTimeOffset? SentAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? JoinedAt);

/// <summary>Looks up an invitation without including its secret in a request URL.</summary>
public sealed record UserInvitationTokenRequest(string Token);

/// <summary>Describes a valid invitation and whether the recipient must sign in.</summary>
public sealed record UserInvitationDetailsResponse(string Email, string TenantName, bool RequiresSignIn, DateTimeOffset ExpiresAt);

/// <summary>Accepts an invitation; only a new account may supply a new password.</summary>
public sealed record AcceptUserInvitationRequest(string Token, string? FirstName, string? LastName, string? Password,
    bool AcceptLegal = false);

/// <summary>Identifies the tenant joined by the recipient.</summary>
/// <param name="UserId">Who accepted; used by the API, not returned to the caller.</param>
public sealed record AcceptedUserInvitationResponse(Guid TenantId,
    [property: System.Text.Json.Serialization.JsonIgnore] Guid UserId = default);
