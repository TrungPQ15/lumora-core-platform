namespace Lumora.Core.Application.DTOs;

public sealed record ConfirmEmailRequest(string Email, string Code);

public sealed record RequestEmailVerificationRequest(string Email);

public sealed record EmailVerificationResponse(
    string Email,
    DateTime ExpiresAt,
    int ResendAfterSeconds);
