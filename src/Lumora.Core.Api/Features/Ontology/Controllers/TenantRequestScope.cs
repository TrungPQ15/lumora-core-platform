using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Api.Features.Ontology.Controllers;

// Resolves the caller's tenant and user and requires active tenant membership; the tenant claim alone does not
// prove membership.
public sealed class TenantRequestScope(
    ICurrentTenantService currentTenant,
    ICurrentUser currentUser,
    ITenantMembershipService membership)
{
    private static readonly AppError TenantRequired = new("TENANT_SCOPE_TENANT_REQUIRED", "A tenant claim is required.", ErrorType.Unauthorized);
    private static readonly AppError UserRequired = new("TENANT_SCOPE_USER_REQUIRED", "An authenticated user is required.", ErrorType.Unauthorized);
    private static readonly AppError MembershipRequired = new("TENANT_SCOPE_MEMBERSHIP_REQUIRED", "The user is not an active member of this tenant.", ErrorType.Forbidden);

    public async Task<(Guid TenantId, Guid UserId, AppError? Error)> ResolveAsync(CancellationToken cancellationToken)
    {
        if (currentTenant.TenantId is not Guid tenantId || tenantId == Guid.Empty) return (default, default, TenantRequired);
        if (currentUser.UserId is not Guid userId || userId == Guid.Empty) return (default, default, UserRequired);
        return await membership.IsActiveMemberAsync(tenantId, userId, cancellationToken)
            ? (tenantId, userId, null)
            : (default, default, MembershipRequired);
    }
}
