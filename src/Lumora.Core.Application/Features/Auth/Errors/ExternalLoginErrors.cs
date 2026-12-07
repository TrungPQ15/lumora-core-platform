using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Auth.Errors;

public static class ExternalLoginErrors
{
    public const string EmailNotVerifiedCode = "EXTERNAL_EMAIL_NOT_VERIFIED";
    public const string EmailMissingCode = "EXTERNAL_EMAIL_MISSING";
    public const string LinkedElsewhereCode = "EXTERNAL_LINKED_ELSEWHERE";
    public const string ProviderAlreadyLinkedCode = "EXTERNAL_PROVIDER_ALREADY_LINKED";
    public const string LastSignInMethodCode = "EXTERNAL_LAST_SIGN_IN_METHOD";
    public const string TicketInvalidCode = "EXTERNAL_TICKET_INVALID";

    public static readonly AppError ProviderUnavailable = new(
        "EXTERNAL_LOGIN_PROVIDER_UNAVAILABLE", "This sign-in provider is not available.", ErrorType.NotFound);
    public static readonly AppError EmailNotVerified = new(
        EmailNotVerifiedCode,
        "An account with this email already exists. Sign in the way you usually do, then link this provider in Settings.",
        ErrorType.Conflict);
    public static readonly AppError EmailMissing = new(
        EmailMissingCode, "The provider did not share an email address, so no account can be found or created.", ErrorType.Validation);
    public static readonly AppError LinkedElsewhere = new(
        LinkedElsewhereCode, "This provider account is already linked to another user.", ErrorType.Conflict);
    public static readonly AppError ProviderAlreadyLinked = new(
        ProviderAlreadyLinkedCode, "Another account from this provider is already linked. Unlink it first.", ErrorType.Conflict);
    public static readonly AppError LastSignInMethod = new(
        LastSignInMethodCode, "This is your only way to sign in. Link another provider before removing it.", ErrorType.Validation);
    public static readonly AppError NotLinked = new(
        "EXTERNAL_LOGIN_NOT_LINKED", "This provider is not linked to your account.", ErrorType.NotFound);
    public static readonly AppError TicketInvalid = new(
        TicketInvalidCode, "The sign-in attempt expired or is invalid. Try again.", ErrorType.Unauthorized);
}
