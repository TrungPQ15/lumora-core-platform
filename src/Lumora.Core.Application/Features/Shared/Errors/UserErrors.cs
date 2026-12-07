using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Errors;

public static class UserErrors
{
    public static readonly AppError SelfLifecycleChange = new(
        "USER_SELF_LIFECYCLE_CHANGE", "You cannot deactivate, remove or delete yourself.", ErrorType.Forbidden);
    public static readonly AppError AccountInactive = new(
        "USER_ACCOUNT_INACTIVE", "The account itself is deactivated; it cannot be reactivated in a tenant.", ErrorType.Conflict);
    public static readonly AppError VerificationRequired = new(
        "USER_VERIFICATION_REQUIRED", "Account lifecycle changes require a verified account.", ErrorType.Conflict);
    public static readonly AppError DeactivateBeforeDelete = new(
        "USER_DEACTIVATE_BEFORE_DELETE", "Deactivate the account before deleting it.", ErrorType.Conflict);
    public static readonly AppError HasRelatedData = new(
        "USER_HAS_RELATED_DATA",
        "The account has memberships or retained application data. Remove unused memberships or keep the account deactivated.",
        ErrorType.Conflict);
    public static readonly AppError NotFound = new(
      "USER_NOT_FOUND",
      "The user was not found.",
      ErrorType.NotFound);

    public static readonly AppError CurrentPasswordInvalid = new(
      "USER_CURRENT_PASSWORD_INVALID",
      "The current password is invalid.",
      ErrorType.Validation);

    public static readonly AppError PasswordRequired = new(
      "USER_PASSWORD_REQUIRED",
      "A password is required.",
      ErrorType.Validation);
}
