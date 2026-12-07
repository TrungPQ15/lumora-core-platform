using System.Security.Claims;
using Lumora.Core.Application.Common.Constants;

namespace Lumora.Core.Api.Features.Auth.Services;

/// <summary>
/// Makes a request's permission claims match the user's current roles. A token keeps the permissions it was issued
/// with for up to an hour; the roles in the database decide, so a revoked permission stops working and a newly granted
/// one (for example after a role edit or a new permission seed) works at once, without signing in again.
/// </summary>
public static class PermissionClaims
{
    public static void Reconcile(ClaimsPrincipal principal, IReadOnlySet<string> effectivePermissions)
    {
        var identities = principal.Identities.ToList();
        foreach (var identity in identities)
        {
            foreach (var claim in identity.FindAll(ClaimNames.Permission)
                         .Where(claim => !effectivePermissions.Contains(claim.Value)).ToArray())
                identity.RemoveClaim(claim);
        }
        if (identities.FirstOrDefault(identity => identity.IsAuthenticated) is not { } primary) return;
        var present = identities.SelectMany(identity => identity.FindAll(ClaimNames.Permission))
            .Select(claim => claim.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var permission in effectivePermissions.Where(permission => !present.Contains(permission)))
            primary.AddClaim(new Claim(ClaimNames.Permission, permission));
    }
}
