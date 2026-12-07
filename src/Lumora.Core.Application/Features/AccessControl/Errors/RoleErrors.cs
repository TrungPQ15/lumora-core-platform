using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Errors;

public static class RoleErrors
{
    public static readonly AppError LastAdministrator = new(
        "ROLE_LAST_ADMINISTRATOR",
        "This change would leave no active person able to manage roles and users here.",
        ErrorType.Conflict);
    /// <summary>The role or person holds permissions the caller does not (2026-12-06).</summary>
    public static readonly AppError HigherAuthority = new(
        "ROLE_HIGHER_AUTHORITY",
        "You cannot change a role or a person that has permissions you do not have.",
        ErrorType.Forbidden);
    public static readonly AppError BuiltIn = new(
        "ROLE_BUILT_IN", "Built-in roles cannot be deleted.", ErrorType.Conflict);
    public static readonly AppError NameRequired = new(
        "ROLE_NAME_REQUIRED",
        "A role name is required.",
        ErrorType.Validation);

    public static readonly AppError NotFound = new(
        "ROLE_NOT_FOUND",
        "The role was not found.",
        ErrorType.NotFound);

    public static readonly AppError Duplicate = new(
        "ROLE_DUPLICATE",
        "A role with this name already exists.",
        ErrorType.Conflict);

    public static readonly AppError InvalidPermission = new(
        "ROLE_INVALID_PERMISSION",
        "One or more permission IDs are invalid.",
        ErrorType.Validation);

    public static readonly AppError ReadOnly = new(
        "ROLE_READ_ONLY",
        "Built-in and platform roles can only be changed with the permission to manage platform roles.",
        ErrorType.Forbidden);

    public static readonly AppError OwnerFixed = new(
        "ROLE_OWNER_FIXED",
        "The Owner role always has every tenant permission and stays active.",
        ErrorType.Conflict);

    public static readonly AppError PermissionNotHeld = new(
        "ROLE_PERMISSION_NOT_HELD",
        "You can only give permissions that you have yourself.",
        ErrorType.Forbidden);

    public static readonly AppError WrongScope = new(
        "ROLE_WRONG_SCOPE",
        "A platform role takes only platform permissions, and a tenant role only tenant permissions.",
        ErrorType.Validation);

    public static readonly AppError TenantRequired = new(
        "ROLE_TENANT_REQUIRED",
        "Choose a tenant first: roles are made inside a tenant.",
        ErrorType.Forbidden);

    public static readonly AppError HasAssignments = new(
        "ROLE_HAS_ASSIGNMENTS",
        "The role cannot be deleted while it has user assignments.",
        ErrorType.Conflict);
}