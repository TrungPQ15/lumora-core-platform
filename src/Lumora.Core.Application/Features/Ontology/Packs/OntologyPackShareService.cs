using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public sealed record OntologyPackPersonResponse(Guid UserId, string Email, string? FullName);

public sealed record OntologyPackShareResponse(Guid UserId, string Email, string? FullName, IReadOnlyList<string> Permissions, DateTime UpdatedAt);

public sealed record OntologyPackSharesResponse(OntologyPackPersonResponse? Owner, IReadOnlyList<OntologyPackShareResponse> Shares,
    // 2026-11-27: the departments it is shared with; their direct members hold these permissions.
    IReadOnlyList<OntologyPackDepartmentShareResponse>? Departments = null);

public sealed record OntologyPackDepartmentShareResponse(Guid DepartmentId, string Name, int MemberCount, IReadOnlyList<string> Permissions,
    DateTime UpdatedAt);

public sealed record OntologyPackDepartmentResponse(Guid DepartmentId, string Name, int MemberCount);

public sealed record SetOntologyPackShareRequest(IReadOnlyList<string>? Permissions);

public interface IOntologyPackShareService
{
    Task<Result<OntologyPackSharesResponse>> ListAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    Task<Result<IReadOnlyList<OntologyPackPersonResponse>>> ListCandidatesAsync(
        Guid tenantId, Guid userId, Guid packId, string? search, CancellationToken cancellationToken);

    // Grants exactly these permissions (an empty list removes the share).
    Task<Result<OntologyPackSharesResponse>> SetAsync(
        Guid tenantId, Guid userId, Guid packId, Guid targetUserId, SetOntologyPackShareRequest request, CancellationToken cancellationToken);

    Task<Result<OntologyPackSharesResponse>> RemoveAsync(Guid tenantId, Guid userId, Guid packId, Guid targetUserId, CancellationToken cancellationToken);

    // 2026-11-27: departments, with the same rules as people.
    Task<Result<IReadOnlyList<OntologyPackDepartmentResponse>>> ListDepartmentCandidatesAsync(
        Guid tenantId, Guid userId, Guid packId, string? search, CancellationToken cancellationToken);

    // Grants exactly these permissions to the department (an empty list removes the share).
    Task<Result<OntologyPackSharesResponse>> SetDepartmentAsync(
        Guid tenantId, Guid userId, Guid packId, Guid departmentId, SetOntologyPackShareRequest request, CancellationToken cancellationToken);

    Task<Result<OntologyPackSharesResponse>> RemoveDepartmentAsync(Guid tenantId, Guid userId, Guid packId, Guid departmentId,
        CancellationToken cancellationToken);
}

/// <summary>
/// Sharing one ontology with people (Phase 13, P13-D2), as the earlier product does, and with departments (2026-11-27:
/// their direct members get the permissions, added to their own). Needs ONTO_SHARE. A person can grant
/// only permissions they hold, the owner cannot be changed, and only active tenant members can be added. A share always
/// includes ONTO_VIEW.
/// </summary>
public sealed class OntologyPackShareService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    IAuditLogWriter auditLogWriter,
    ILogger<OntologyPackShareService> logger) : IOntologyPackShareService
{
    private const int CandidateLimit = 20;

    private static readonly Dictionary<string, OntologyPackPermission> ByName = new(StringComparer.Ordinal)
    {
        [OntologyPackPermissionNames.View] = OntologyPackPermission.View,
        [OntologyPackPermissionNames.Manage] = OntologyPackPermission.Manage,
        [OntologyPackPermissionNames.Publish] = OntologyPackPermission.Publish,
        [OntologyPackPermissionNames.Delete] = OntologyPackPermission.Delete,
        [OntologyPackPermissionNames.Share] = OntologyPackPermission.Share
    };

    public async Task<Result<OntologyPackSharesResponse>> ListAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        return error is not null ? Result<OntologyPackSharesResponse>.Failure(error) : Result<OntologyPackSharesResponse>.Success(await MapAsync(pack!, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<OntologyPackPersonResponse>>> ListCandidatesAsync(
        Guid tenantId, Guid userId, Guid packId, string? search, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        if (error is not null) return Result<IReadOnlyList<OntologyPackPersonResponse>>.Failure(error);
        var term = search?.Trim();
        if (term is { Length: > 100 }) term = term[..100];
        var people = await packs.ListShareCandidatesAsync(tenantId, packId, pack!.CreatedByUserId, term, CandidateLimit, cancellationToken);
        return Result<IReadOnlyList<OntologyPackPersonResponse>>.Success(people.Select(person => new OntologyPackPersonResponse(person.UserId, person.Email, person.FullName)).ToArray());
    }

    public async Task<Result<OntologyPackSharesResponse>> SetAsync(
        Guid tenantId, Guid userId, Guid packId, Guid targetUserId, SetOntologyPackShareRequest request, CancellationToken cancellationToken)
    {
        var names = request.Permissions ?? [];
        if (names.Any(name => !ByName.ContainsKey(name)))
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SHARE_PERMISSION_UNKNOWN", $"Unknown permission. Use {string.Join(", ", ByName.Keys)}.", ("permissions", string.Join(", ", ByName.Keys))));
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        if (error is not null) return Result<OntologyPackSharesResponse>.Failure(error);
        if (targetUserId == pack!.CreatedByUserId)
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SHARE_OWNER_FIXED", "The owner has every permission and cannot be changed."));
        if (targetUserId == userId)
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SHARE_SELF", "You cannot change your own access."));
        var requested = names.Aggregate(OntologyPackPermission.None, (all, name) => all | ByName[name]);
        if (requested == OntologyPackPermission.None) return await RemoveAsync(tenantId, userId, packId, targetUserId, cancellationToken);
        requested |= OntologyPackPermission.View;
        var own = await access.PermissionsAsync(pack!, userId, cancellationToken);
        if ((requested & ~own) != OntologyPackPermission.None)
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.AccessDenied);
        if (await packs.GetActiveMemberAsync(tenantId, targetUserId, cancellationToken) is null)
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SHARE_NOT_MEMBER", "Only active members of this organization can be added."));

        var now = DateTime.UtcNow;
        var share = await packs.GetShareAsync(tenantId, packId, targetUserId, cancellationToken);
        if (share is null)
        {
            share = new OntologyPackShareEntity { TenantId = tenantId, PackId = packId, UserId = targetUserId, SharedByUserId = userId, CreatedAt = now };
            packs.AddShare(share);
        }
        share.Permissions = requested;
        share.UpdatedAt = now;
        await packs.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, packId, targetUserId, OntologyPackAccess.Names(requested));
        return Result<OntologyPackSharesResponse>.Success(await MapAsync(pack, cancellationToken));
    }

    public async Task<Result<OntologyPackSharesResponse>> RemoveAsync(Guid tenantId, Guid userId, Guid packId, Guid targetUserId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        if (error is not null) return Result<OntologyPackSharesResponse>.Failure(error);
        var share = await packs.GetShareAsync(tenantId, packId, targetUserId, cancellationToken);
        if (share is not null)
        {
            packs.RemoveShare(share);
            await packs.SaveChangesAsync(cancellationToken);
            await AuditAsync(tenantId, userId, packId, targetUserId, []);
        }
        return Result<OntologyPackSharesResponse>.Success(await MapAsync(pack!, cancellationToken));
    }

    public async Task<Result<IReadOnlyList<OntologyPackDepartmentResponse>>> ListDepartmentCandidatesAsync(
        Guid tenantId, Guid userId, Guid packId, string? search, CancellationToken cancellationToken)
    {
        var (_, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        if (error is not null) return Result<IReadOnlyList<OntologyPackDepartmentResponse>>.Failure(error);
        var term = search?.Trim();
        if (term is { Length: > 100 }) term = term[..100];
        var departments = await packs.ListDepartmentCandidatesAsync(tenantId, packId, term, CandidateLimit, cancellationToken);
        return Result<IReadOnlyList<OntologyPackDepartmentResponse>>.Success(departments
            .Select(department => new OntologyPackDepartmentResponse(department.DepartmentId, department.Name, department.MemberCount)).ToArray());
    }

    public async Task<Result<OntologyPackSharesResponse>> SetDepartmentAsync(
        Guid tenantId, Guid userId, Guid packId, Guid departmentId, SetOntologyPackShareRequest request, CancellationToken cancellationToken)
    {
        var names = request.Permissions ?? [];
        if (names.Any(name => !ByName.ContainsKey(name)))
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SHARE_PERMISSION_UNKNOWN", $"Unknown permission. Use {string.Join(", ", ByName.Keys)}.", ("permissions", string.Join(", ", ByName.Keys))));
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        if (error is not null) return Result<OntologyPackSharesResponse>.Failure(error);
        var requested = names.Aggregate(OntologyPackPermission.None, (all, name) => all | ByName[name]);
        if (requested == OntologyPackPermission.None) return await RemoveDepartmentAsync(tenantId, userId, packId, departmentId, cancellationToken);
        requested |= OntologyPackPermission.View;
        var own = await access.PermissionsAsync(pack!, userId, cancellationToken);
        if ((requested & ~own) != OntologyPackPermission.None)
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.AccessDenied);
        if (await packs.GetDepartmentAsync(tenantId, departmentId, cancellationToken) is null)
            return Result<OntologyPackSharesResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SHARE_DEPARTMENT_INVALID", "Only departments of this organization can be added."));

        var now = DateTime.UtcNow;
        var share = await packs.GetDepartmentShareAsync(tenantId, packId, departmentId, cancellationToken);
        if (share is null)
        {
            share = new OntologyPackDepartmentShareEntity
            {
                TenantId = tenantId,
                PackId = packId,
                DepartmentId = departmentId,
                SharedByUserId = userId,
                CreatedAt = now
            };
            packs.AddDepartmentShare(share);
        }
        share.Permissions = requested;
        share.UpdatedAt = now;
        await packs.SaveChangesAsync(cancellationToken);
        await AuditDepartmentAsync(tenantId, userId, packId, departmentId, OntologyPackAccess.Names(requested));
        return Result<OntologyPackSharesResponse>.Success(await MapAsync(pack!, cancellationToken));
    }

    public async Task<Result<OntologyPackSharesResponse>> RemoveDepartmentAsync(Guid tenantId, Guid userId, Guid packId, Guid departmentId,
        CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyPackPermission.Share, cancellationToken);
        if (error is not null) return Result<OntologyPackSharesResponse>.Failure(error);
        var share = await packs.GetDepartmentShareAsync(tenantId, packId, departmentId, cancellationToken);
        if (share is not null)
        {
            packs.RemoveDepartmentShare(share);
            await packs.SaveChangesAsync(cancellationToken);
            await AuditDepartmentAsync(tenantId, userId, packId, departmentId, []);
        }
        return Result<OntologyPackSharesResponse>.Success(await MapAsync(pack!, cancellationToken));
    }

    private async Task<OntologyPackSharesResponse> MapAsync(OntologyPackEntity pack, CancellationToken cancellationToken)
    {
        var owner = await packs.GetActiveMemberAsync(pack.TenantId, pack.CreatedByUserId, cancellationToken);
        var shares = await packs.ListSharesAsync(pack.TenantId, pack.Id, cancellationToken);
        var departments = await packs.ListDepartmentSharesAsync(pack.TenantId, [pack.Id], cancellationToken);
        return new(owner is null ? null : new OntologyPackPersonResponse(owner.UserId, owner.Email, owner.FullName),
            shares.Select(share => new OntologyPackShareResponse(share.UserId, share.Email, share.FullName,
                OntologyPackAccess.Names(share.Permissions), share.UpdatedAt)).ToArray(),
            departments.Select(department => new OntologyPackDepartmentShareResponse(department.DepartmentId, department.Name,
                department.MemberCount, OntologyPackAccess.Names(department.Permissions), department.UpdatedAt)).ToArray());
    }

    private async Task AuditDepartmentAsync(Guid tenantId, Guid userId, Guid packId, Guid departmentId, IReadOnlyList<string> permissions)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(tenantId, userId, AuditActions.OntologyPackShared, AuditEntityTypes.OntologyPack,
                packId, AuditOutcome.Succeeded, null, null, null,
                JsonSerializer.SerializeToDocument(new { packId, departmentId, permissions })), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Audit of an ontology department share failed. PackId={PackId}", packId);
        }
    }

    private async Task AuditAsync(Guid tenantId, Guid userId, Guid packId, Guid targetUserId, IReadOnlyList<string> permissions)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(tenantId, userId, AuditActions.OntologyPackShared, AuditEntityTypes.OntologyPack,
                packId, AuditOutcome.Succeeded, null, null, null,
                JsonSerializer.SerializeToDocument(new { packId, userId = targetUserId, permissions })), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Audit of an ontology share failed. PackId={PackId}", packId);
        }
    }
}
