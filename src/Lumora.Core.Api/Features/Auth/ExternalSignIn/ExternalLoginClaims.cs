using System.Security.Claims;
using Lumora.Core.Application.Features.Auth;
using Lumora.Core.Application.Features.Auth.Contracts;

namespace Lumora.Core.Api.Features.Auth.ExternalSignIn;

/// <summary>Reads the identity a provider handler produced. The provider's own tokens are never kept.</summary>
public static class ExternalLoginClaims
{
    public const string EmailVerified = "email_verified";

    public static ExternalLoginInfo? Read(string provider, ClaimsPrincipal principal)
    {
        var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(subject)) return null;

        var email = principal.FindFirstValue(ClaimTypes.Email);
        return new ExternalLoginInfo(
            provider,
            subject,
            string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            !string.IsNullOrWhiteSpace(email) && IsEmailVerified(provider, principal.FindFirstValue(EmailVerified)),
            principal.FindFirstValue(ClaimTypes.GivenName),
            principal.FindFirstValue(ClaimTypes.Surname),
            principal.FindFirstValue(ClaimTypes.Name));
    }

    /// <summary>
    /// Google states whether it verified the email. Facebook and Microsoft accounts (work and
    /// school directories set the address freely) are never trusted for linking.
    /// </summary>
    public static bool IsEmailVerified(string provider, string? claim) => provider switch
    {
        ExternalLoginProviders.Google => string.Equals(claim, "true", StringComparison.OrdinalIgnoreCase),
        _ => false
    };
}
