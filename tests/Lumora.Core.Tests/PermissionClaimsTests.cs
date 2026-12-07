using System.Security.Claims;
using Lumora.Core.Api.Features.Auth.Services;
using Lumora.Core.Application.Common.Constants;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class PermissionClaimsTests
{
    [Fact]
    public void Request_permissions_follow_the_current_roles_not_the_token()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimNames.Permission, "CAN_VIEW_USER"),
            new Claim(ClaimNames.Permission, "CAN_DELETE_USER"),
            new Claim("sub", "user-1")
        ], "Bearer");
        var principal = new ClaimsPrincipal(identity);

        // CAN_DELETE_USER was revoked and CAN_MANAGE_JOBS granted after the token was issued.
        PermissionClaims.Reconcile(principal, new HashSet<string>(StringComparer.Ordinal) { "CAN_VIEW_USER", "CAN_MANAGE_JOBS" });

        var permissions = principal.FindAll(ClaimNames.Permission).Select(claim => claim.Value).Order().ToArray();
        Assert.Equal(["CAN_MANAGE_JOBS", "CAN_VIEW_USER"], permissions);
        Assert.Equal("user-1", principal.FindFirst("sub")?.Value);

        PermissionClaims.Reconcile(principal, new HashSet<string>(StringComparer.Ordinal) { "CAN_VIEW_USER", "CAN_MANAGE_JOBS" });
        Assert.Equal(2, principal.FindAll(ClaimNames.Permission).Count());
    }

    [Fact]
    public void An_unauthenticated_principal_gains_nothing()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        PermissionClaims.Reconcile(principal, new HashSet<string>(StringComparer.Ordinal) { "CAN_MANAGE_JOBS" });
        Assert.Empty(principal.FindAll(ClaimNames.Permission));
    }
}
