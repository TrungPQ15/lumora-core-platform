namespace Lumora.Core.Domain.Enums;

/// <summary>
/// Where a permission or a role applies (roles per tenant, 2026-11-26). Platform permissions are about no single tenant
/// (tenants, the AI model catalog, jobs, …) and only platform roles hold them; platform roles are given to the account.
/// Tenant permissions are held through the roles a member has in one tenant and count only while that tenant is current.
/// </summary>
public enum PermissionScope
{
    Tenant = 0,
    Platform = 1
}
