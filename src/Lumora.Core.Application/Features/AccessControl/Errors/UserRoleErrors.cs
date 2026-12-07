using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Errors;

public static class UserRoleErrors
{
    public static readonly AppError NotFound = new(
      "USER_ROLE_NOT_FOUND",
      "The user role assignment was not found.",
      ErrorType.NotFound);

    public static readonly AppError UserNotFound = new(
      "USER_ROLE_USER_NOT_FOUND",
      "The user was not found.",
      ErrorType.NotFound);

    public static readonly AppError RoleNotFound = new(
      "USER_ROLE_ROLE_NOT_FOUND",
      "The role was not found.",
      ErrorType.NotFound);

    public static readonly AppError UserIdMismatch = new(
      "USER_ROLE_USER_ID_MISMATCH",
      "The route userId must match the request UserId.",
      ErrorType.Validation);

    public static readonly AppError InvalidMetadata = new(
      "USER_ROLE_INVALID_METADATA",
      "Metadata must be valid JSON.",
      ErrorType.Validation);

    public static readonly AppError Duplicate = new(
      "USER_ROLE_DUPLICATE",
      "The user already has this role assigned.",
      ErrorType.Conflict);

    public static readonly AppError NotMember = new(
      "USER_ROLE_NOT_MEMBER",
      "The person is not a member of this tenant.",
      ErrorType.NotFound);

    public static readonly AppError PlatformRoleForbidden = new(
      "USER_ROLE_PLATFORM_ROLE_FORBIDDEN",
      "Platform roles can only be given or taken away with the permission to manage platform roles.",
      ErrorType.Forbidden);
}
