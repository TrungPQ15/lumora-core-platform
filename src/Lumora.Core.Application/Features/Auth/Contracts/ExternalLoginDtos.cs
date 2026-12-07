namespace Lumora.Core.Application.Features.Auth.Contracts;

/// <summary>Who the provider says signed in. <paramref name="EmailVerified"/> is true only when the provider vouches for the email.</summary>
public sealed record ExternalLoginInfo(
    string Provider,
    string ProviderUserId,
    string? Email,
    bool EmailVerified,
    string? FirstName,
    string? LastName,
    string? DisplayName);

/// <summary>The account an external sign-in resolved to, or the email that must be verified first.</summary>
public sealed record ExternalSignInResolution(
    Lumora.Core.Application.DTOs.UserResponse? User,
    string? EmailToVerify)
{
    public static ExternalSignInResolution SignedIn(Lumora.Core.Application.DTOs.UserResponse user) => new(user, null);
    public static ExternalSignInResolution VerifyEmail(string email) => new(null, email);
}

public sealed record ExternalTicketRequest(string Ticket, string CodeVerifier, string? InvitationToken = null);

public sealed record ExternalEmailVerificationResponse(bool RequiresEmailVerification, string Email);

public sealed record ExternalProvidersResponse(IReadOnlyList<string> Providers);

public sealed record LinkedLoginResponse(string Provider, string? Email, DateTime LinkedAt);

public sealed record LinkedLoginsResponse(bool HasPassword, IReadOnlyList<LinkedLoginResponse> Logins);
