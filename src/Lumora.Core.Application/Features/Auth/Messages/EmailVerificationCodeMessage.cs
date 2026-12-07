namespace Lumora.Core.Application.Features.Auth.Messages;

/// <summary>An emailed one-time code. <paramref name="TemplateKey"/> picks the email (null: email verification, as
/// messages from before password reset had none; or <c>auth.password_reset</c>).</summary>
public sealed record EmailVerificationCodeMessage(
    string RecipientEmail,
    string Code,
    DateTime ExpiresAt,
    string? TemplateKey = null);
