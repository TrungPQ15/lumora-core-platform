using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Auth.Errors;

public static class UserInvitationErrors
{
    public static readonly AppError Invalid = new("USER_INVITATION_INVALID", "The invitation is invalid, expired or already accepted.", ErrorType.Validation);
    public static readonly AppError Unavailable = new("USER_INVITATION_UNAVAILABLE", "This account or tenant membership is unavailable. Contact an administrator.", ErrorType.Forbidden);
    public static readonly AppError Forbidden = new("USER_INVITATION_FORBIDDEN", "Active membership of the invitation tenant is required.", ErrorType.Forbidden);
    public static readonly AppError InvalidOrigin = new("USER_INVITATION_INVALID_ORIGIN", "Use an active, registered portal domain for this tenant.", ErrorType.Validation);
    public static readonly AppError AlreadyMember = new("USER_INVITATION_ALREADY_MEMBER", "This user is already an active member of this tenant.", ErrorType.Conflict);
    public static readonly AppError Cooldown = new("USER_INVITATION_COOLDOWN", "Wait 60 seconds before sending another invitation to this email.", ErrorType.Validation);
    public static readonly AppError NotFound = new("USER_INVITATION_NOT_FOUND", "The invitation was not found.", ErrorType.NotFound);
    public static readonly AppError AlreadyAccepted = new("USER_INVITATION_ALREADY_ACCEPTED", "This invitation was already accepted.", ErrorType.Conflict);
    public static readonly AppError SignInRequired = new("USER_INVITATION_SIGN_IN_REQUIRED", "Sign in with the invited email address before accepting. Existing passwords cannot be changed through an invitation.", ErrorType.Unauthorized);
}
