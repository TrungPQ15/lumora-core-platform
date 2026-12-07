namespace Lumora.Core.Domain.Enums;

/// <summary>What an emailed one-time code proves: the email address (sign-up) or the right to set a new password.</summary>
public enum EmailCodePurpose
{
    EmailVerification = 0,
    PasswordReset = 1
}
