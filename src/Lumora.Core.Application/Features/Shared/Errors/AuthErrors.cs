using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Errors;

/// <summary>Sign-in errors; each has its own code so the web words it in the reader's language (errors.code.*).</summary>
public static class AuthErrors
{
    public static readonly AppError DeviceSessionInvalid = new(
        "AUTH_DEVICE_SESSION_INVALID", "The device session is invalid or expired.", ErrorType.Unauthorized);
    public static readonly AppError ReauthenticationRequired = new(
        "AUTH_REAUTHENTICATION_REQUIRED", "Sign in again before trusting this device.", ErrorType.Forbidden);
    public static readonly AppError FieldsIsRequired = new AppError("AUTH_FIELDS_REQUIRED", "Some fields is required", ErrorType.Validation);
    /// <summary>Too many wrong passwords for this email in a short time (<see cref="Services.SignInThrottle"/>).</summary>
    public static readonly AppError TooManySignInAttempts = new AppError("AUTH_TOO_MANY_ATTEMPTS",
        "Too many sign-in attempts for this account. Wait a few minutes and try again, or reset your password.",
        ErrorType.TooManyRequests);
    public static readonly AppError UserNameOrPasswordIsWrong = new AppError("AUTH_INVALID_CREDENTIALS", "UserName or password is wrong", ErrorType.NotFound);
    public static readonly AppError EmailAlreadyExists = new AppError(
        "AUTH_EMAIL_TAKEN",
        "A user with this email already exists.",
        ErrorType.Conflict);
    public static readonly AppError VerificationCodeInvalid = new AppError(
        "AUTH_CODE_INVALID",
        "The verification code is invalid or expired.",
        ErrorType.Validation);
    public static readonly AppError VerificationCodeCooldown = new AppError(
        "AUTH_CODE_COOLDOWN",
        "A new verification code is not available yet.",
        ErrorType.Validation);
    public static readonly AppError EmailNotVerified = new AppError(
        "AUTH_EMAIL_NOT_VERIFIED",
        "Email verification is required.",
        ErrorType.Forbidden);
    public static readonly AppError AccountInactive = new AppError(
        "AUTH_ACCOUNT_INACTIVE",
        "The user account is inactive.",
        ErrorType.Forbidden);
    public static readonly AppError TwoFactorCodeInvalid = new AppError(
        "AUTH_TWO_FACTOR_INVALID",
        "The verification code is invalid or expired.",
        ErrorType.Unauthorized);
    public static readonly AppError TwoFactorAlreadyEnabled = new AppError(
        "AUTH_TWO_FACTOR_ENABLED",
        "Two-factor authentication is already enabled.",
        ErrorType.Conflict);
}