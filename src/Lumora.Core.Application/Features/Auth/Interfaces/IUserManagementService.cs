using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Services;

/// <summary>The Users page acts on people in the current tenant (roles per tenant, 2026-11-26).</summary>
public interface IUserManagementService
{
    /// <summary>Suspends or resumes the person's membership in the tenant; the account itself is unchanged.</summary>
    Task<Result> SetActiveAsync(Guid tenantId, Guid userId, Guid actorId, bool active, CancellationToken cancellationToken);

    /// <summary>Ends the person's membership in the tenant and drops their roles there.</summary>
    Task<Result> RemoveFromTenantAsync(Guid tenantId, Guid userId, Guid actorId, CancellationToken cancellationToken);

    Task<Result> DeleteAsync(Guid userId, Guid actorId, CancellationToken cancellationToken);
}
