using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Tenants.Errors;

public static class TenantErrors
{
    public static readonly AppError StatusActionRequired = new(
        "TENANT_STATUS_ACTION_REQUIRED",
        "Use the separately authorized activate or deactivate action to change tenant status.",
        ErrorType.Forbidden);
    public static readonly AppError NotFound = new(
        "TENANT_NOT_FOUND",
        "No active tenant is configured for the provided host.",
        ErrorType.NotFound);

    public static readonly AppError InvalidHost = new(
        "TENANT_INVALID_HOST",
        "The provided host is invalid.",
        ErrorType.Validation);

    public static readonly AppError InvalidTenantContext = new(
        "TENANT_INVALID_TENANT_CONTEXT",
        "The requested tenant context is invalid.",
        ErrorType.Validation);

    public static readonly AppError MembershipRequired = new(
        "TENANT_MEMBERSHIP_REQUIRED",
        "The user is not an active member of this tenant.",
        ErrorType.Forbidden);

    public static readonly AppError RegistrationDisabled = new(
        "TENANT_REGISTRATION_DISABLED",
        "Self-registration is disabled for this private tenant.",
        ErrorType.Forbidden);

    public static readonly AppError TenantManagementNotFound = new(
        "TENANT_MANAGEMENT_NOT_FOUND",
        "The tenant was not found.",
        ErrorType.NotFound);

    public static readonly AppError TenantInactive = new(
        "TENANT_INACTIVE",
        "The tenant is inactive.",
        ErrorType.Forbidden);

    public static readonly AppError SlugAlreadyExists = new(
        "TENANT_SLUG_ALREADY_EXISTS",
        "A tenant with this slug already exists.",
        ErrorType.Conflict);

    public static readonly AppError DomainAlreadyExists = new(
        "TENANT_DOMAIN_ALREADY_EXISTS",
        "This host is already assigned to a tenant.",
        ErrorType.Conflict);

    public static readonly AppError DomainNotFound = new(
        "TENANT_DOMAIN_NOT_FOUND",
        "The tenant domain was not found.",
        ErrorType.NotFound);

    public static readonly AppError MemberNotFound = new(
        "TENANT_MEMBER_NOT_FOUND",
        "The tenant membership was not found.",
        ErrorType.NotFound);

    public static readonly AppError MemberAlreadyExists = new(
        "TENANT_MEMBER_ALREADY_EXISTS",
        "The user already has a membership in this tenant.",
        ErrorType.Conflict);

    public static readonly AppError UserNotFound = new(
        "TENANT_USER_NOT_FOUND",
        "No user account exists with this email.",
        ErrorType.NotFound);

    public static readonly AppError UserInactive = new(
        "TENANT_USER_INACTIVE",
        "The user account must be verified and active before the membership can be activated.",
        ErrorType.Forbidden);
}