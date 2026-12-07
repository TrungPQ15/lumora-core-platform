using Lumora.Core.Application.Common;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Packs;

/// <summary>What a call needs on an ontology: View (ONTO_VIEW), Edit (ONTO_MANAGE) or Manage (ONTO_PUBLISH).</summary>
public enum OntologyAccessRequirement
{
    View = 1,
    Edit = 2,
    Manage = 3
}

/// <summary>
/// Access to one ontology (Phase 15, P15-D2): its owner (the creator) and people with the tenant permission
/// CAN_MANAGE_ONTOLOGY have every permission; others have what a share gives them. The tenant is the only boundary.
/// </summary>
public interface IOntologyAccessService
{
    Task<OntologyPackPermission> PermissionsAsync(OntologyPackEntity pack, Guid userId, CancellationToken cancellationToken);

    // True when the caller has CAN_MANAGE_ONTOLOGY (every permission on every ontology).
    bool ManagesAll(Guid userId);

    // True when the caller may create or import ontologies (CAN_CREATE_ONTOLOGY or CAN_MANAGE_ONTOLOGY).
    bool CanCreate(Guid userId);

    // The caller's role on the ontology (null: none), for the Ontology Language's role rules.
    Task<OntologyRole?> GetRoleAsync(OntologyPackEntity pack, Guid userId, CancellationToken cancellationToken);

    /// <summary>Returns null when allowed; PackNotFound when the caller may not view the ontology; AccessDenied when
    /// they may view it but not do this.</summary>
    Task<AppError?> AuthorizeAsync(OntologyPackEntity pack, Guid userId, OntologyAccessRequirement requirement,
        CancellationToken cancellationToken);

    Task<AppError?> AuthorizeAsync(Guid tenantId, Guid userId, Guid packId, OntologyAccessRequirement requirement,
        CancellationToken cancellationToken);
}

public sealed class OntologyAccessService(IOntologyPackRepository packs, ICurrentUser currentUser) : IOntologyAccessService
{
    public async Task<OntologyPackPermission> PermissionsAsync(OntologyPackEntity pack, Guid userId, CancellationToken cancellationToken)
    {
        if (pack.CreatedByUserId == userId || ManagesAll(userId)) return OntologyPackPermission.All;
        var share = await packs.GetShareAsync(pack.TenantId, pack.Id, userId, cancellationToken);
        // 2026-11-27: plus what the person's departments were given (the union).
        return (share?.Permissions ?? OntologyPackPermission.None) |
            await packs.GetDepartmentPermissionsAsync(pack.TenantId, pack.Id, userId, cancellationToken);
    }

    public async Task<OntologyRole?> GetRoleAsync(OntologyPackEntity pack, Guid userId, CancellationToken cancellationToken) =>
        OntologyAccessPolicy.RoleOf(await PermissionsAsync(pack, userId, cancellationToken));

    public async Task<AppError?> AuthorizeAsync(OntologyPackEntity pack, Guid userId, OntologyAccessRequirement requirement,
        CancellationToken cancellationToken)
    {
        var permissions = await PermissionsAsync(pack, userId, cancellationToken);
        if (!permissions.HasFlag(OntologyPackPermission.View)) return OntologyErrors.PackNotFound;
        return permissions.HasFlag(OntologyAccessPolicy.Required(requirement)) ? null : OntologyErrors.AccessDenied;
    }

    public async Task<AppError?> AuthorizeAsync(Guid tenantId, Guid userId, Guid packId, OntologyAccessRequirement requirement,
        CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        return pack is null ? OntologyErrors.PackNotFound : await AuthorizeAsync(pack, userId, requirement, cancellationToken);
    }

    // The override applies to the signed-in caller only: background work runs for a person whose own permissions the
    // delegated-principal check verifies.
    public bool CanCreate(Guid userId) =>
        currentUser.UserId == userId && (currentUser.Permissions.Contains(Permissions.Ontology.Create, StringComparer.Ordinal) ||
            currentUser.Permissions.Contains(Permissions.Ontology.Manage, StringComparer.Ordinal));

    public bool ManagesAll(Guid userId) =>
        currentUser.UserId == userId && currentUser.Permissions.Contains(Permissions.Ontology.Manage, StringComparer.Ordinal);
}

public static class OntologyAccessPolicy
{
    public static OntologyPackPermission Required(OntologyAccessRequirement requirement) => requirement switch
    {
        OntologyAccessRequirement.View => OntologyPackPermission.View,
        OntologyAccessRequirement.Edit => OntologyPackPermission.Manage,
        _ => OntologyPackPermission.Publish
    };

    public static OntologyRole? RoleOf(OntologyPackPermission permissions) =>
        permissions.HasFlag(OntologyPackPermission.Publish) ? OntologyRole.Owner
        : permissions.HasFlag(OntologyPackPermission.Manage) ? OntologyRole.Editor
        : permissions.HasFlag(OntologyPackPermission.View) ? OntologyRole.Viewer
        : null;

    public static OntologyPackPermission FromRole(OntologyRole? role) => role switch
    {
        OntologyRole.Owner => OntologyPackPermission.All,
        OntologyRole.Editor => OntologyPackPermission.View | OntologyPackPermission.Manage,
        OntologyRole.Viewer => OntologyPackPermission.View,
        _ => OntologyPackPermission.None
    };
}
