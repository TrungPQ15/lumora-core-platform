using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public interface IOntologyPackQueryService
{
    // Phase 13: ontologies other people shared with the caller (the caller does not own them).
    Task<Result<IReadOnlyList<OntologyPackResponse>>> ListSharedWithMeAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    // Every ontology of the tenant the caller may view: their own, shared with them, or all with CAN_MANAGE_ONTOLOGY.
    Task<Result<IReadOnlyList<OntologyPackResponse>>> ListAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    Task<Result<OntologyPackResponse>> GetAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    Task<Result<OntologyPackVersionResponse>> GetVersionAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken);

    Task<Result<OntologyValidationResponse>> ValidateAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken);

    Task<Result<string>> ExportAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken);

    // Phase 23: the agents that read the pack; needs view access to the pack.
    Task<Result<IReadOnlyList<OntologyPackAgentResponse>>> ListAgentsAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    // Packs with at least one published version that the user may select for an agent.
    Task<Result<IReadOnlyList<SelectableOntologyPackResponse>>> ListSelectableAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken);
}

internal static class OntologyPackAccess
{
    // Loads the pack and checks what the caller may do with it (P13-D2, P15-D2): the owner's (the creator's) and the
    // administrator's full permissions, or a share. A pack the caller cannot view is reported as missing. Edit maps to
    // ONTO_MANAGE and Manage to ONTO_PUBLISH.
    public static Task<(OntologyPackEntity? Pack, OntologyRole Role, AppError? Error)> AuthorizeAsync(
        IOntologyPackRepository packs, IOntologyAccessService access, Guid tenantId, Guid userId, Guid packId,
        OntologyAccessRequirement requirement, CancellationToken cancellationToken) =>
        AuthorizeAsync(packs, access, tenantId, userId, packId, OntologyAccessPolicy.Required(requirement), cancellationToken);

    public static async Task<(OntologyPackEntity? Pack, OntologyRole Role, AppError? Error)> AuthorizeAsync(
        IOntologyPackRepository packs, IOntologyAccessService access, Guid tenantId, Guid userId, Guid packId,
        OntologyPackPermission required, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null) return (null, default, OntologyErrors.PackNotFound);
        var permissions = await access.PermissionsAsync(pack, userId, cancellationToken);
        if (!permissions.HasFlag(OntologyPackPermission.View)) return (null, default, OntologyErrors.PackNotFound);
        if (!permissions.HasFlag(required)) return (null, default, OntologyErrors.AccessDenied);
        // An archived pack is read-only; deleting its data (purge) is the one change it still takes.
        if (required != OntologyPackPermission.View && required != OntologyPackPermission.Delete && pack.ArchivedAt is not null)
            return (null, default, OntologyErrors.PackArchived);
        return (pack, OntologyAccessPolicy.RoleOf(permissions) ?? OntologyRole.Viewer, null);
    }

    // The earlier product's permission names (ONTO_VIEW, ...), in a stable order.
    public static IReadOnlyList<string> Names(OntologyPackPermission permissions) =>
        new (OntologyPackPermission Flag, string Name)[]
        {
            (OntologyPackPermission.View, OntologyPackPermissionNames.View), (OntologyPackPermission.Manage, OntologyPackPermissionNames.Manage),
            (OntologyPackPermission.Publish, OntologyPackPermissionNames.Publish), (OntologyPackPermission.Delete, OntologyPackPermissionNames.Delete),
            (OntologyPackPermission.Share, OntologyPackPermissionNames.Share)
        }.Where(item => permissions.HasFlag(item.Flag)).Select(item => item.Name).ToArray();

    public static OntologyPackResponse Map(OntologyPackEntity pack, OntologyRole role) =>
        Map(pack, role, OntologyAccessPolicy.FromRole(role), false);

    public static OntologyPackResponse Map(OntologyPackEntity pack, OntologyRole role, OntologyPackPermission permissions, bool isOwner) => new(
        pack.Id, pack.ApiName, pack.DisplayName, pack.Description, pack.Visibility,
        pack.Groups.ToArray(), pack.CreatedAt, pack.UpdatedAt, pack.ArchivedAt,
        pack.Versions.OrderByDescending(version => version.Number).Select(Summary).ToArray(),
        new OntologyPackAccessResponse(role, permissions.HasFlag(OntologyPackPermission.Manage), permissions.HasFlag(OntologyPackPermission.Publish),
            Names(permissions), isOwner, permissions.HasFlag(OntologyPackPermission.Delete), permissions.HasFlag(OntologyPackPermission.Share)),
        pack.SystemKey is null ? pack.CreatedByUserId : null, pack.SystemKey);

    // Maps with the caller's permissions (owner, administrator or share).
    public static async Task<OntologyPackResponse> MapForAsync(IOntologyAccessService access,
        OntologyPackEntity pack, Guid userId, CancellationToken cancellationToken)
    {
        var permissions = await access.PermissionsAsync(pack, userId, cancellationToken);
        return Map(pack, OntologyAccessPolicy.RoleOf(permissions) ?? OntologyRole.Viewer, permissions, pack.CreatedByUserId == userId);
    }

    public static OntologyPackVersionSummary Summary(OntologyPackVersionEntity version) =>
        new(version.Id, version.Number, version.Status, version.CreatedAt, version.PublishedAt);

    public static OntologyPackVersionResponse MapVersion(OntologyPackEntity pack, OntologyPackVersionEntity version)
    {
        var model = OntologyModelCodec.FromVersion(pack, version);
        return new(version.Id, version.PackId, version.Number, version.Status, version.OperationalSpec, version.Notes,
            version.ContentHash, version.CreatedAt, version.UpdatedAt, version.PublishedAt,
            new OntologyDefinitionsResponse(model.ValueTypes, model.ObjectTypes, model.LinkTypes, model.ActionTypes,
                model.Functions, model.Datasources), version.Imports.ToArray());
    }

    public static IReadOnlySet<string> ImplementationKeys(IOntologyFunctionRegistry functions) =>
        functions.Catalog.Select(function => function.ApiName).ToHashSet(StringComparer.Ordinal);

    public static OntologyValidationResponse Validation(IReadOnlyList<OntologyIssue> issues) =>
        new(issues.All(issue => issue.Severity != OntologyIssueSeverity.Error), issues);
}

public sealed class OntologyPackQueryService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    IOntologyFunctionRegistry functions,
    IOntologyModelComposer? composer = null,
    IOntologySystemPackSync? systemPacks = null) : IOntologyPackQueryService
{
    private readonly IOntologyModelComposer _composer = composer ?? new OntologyModelComposer(packs);

    public async Task<Result<IReadOnlyList<OntologyPackResponse>>> ListAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var result = new List<OntologyPackResponse>();
        foreach (var pack in await VisibleAsync(tenantId, userId, cancellationToken))
            result.Add(await OntologyPackAccess.MapForAsync(access, pack, userId, cancellationToken));
        // Who each pack is shared with, for those who may share it (the same people the share dialog lists).
        var shareable = result.Where(pack => pack.Access.CanShare).Select(pack => pack.Id).ToArray();
        var people = (await packs.ListSharedPeopleAsync(tenantId, shareable, cancellationToken)).ToLookup(person => person.PackId);
        var departments = (await packs.ListDepartmentSharesAsync(tenantId, shareable, cancellationToken)).ToLookup(share => share.PackId);
        return Result<IReadOnlyList<OntologyPackResponse>>.Success(result.Select(pack => pack.Access.CanShare
            ? pack with
            {
                Sharing = new OntologyPackSharingSummary(people[pack.Id].Count(), people[pack.Id].Take(SharingPreview)
                    .Select(person => new OntologyPackSharedPerson(person.UserId, person.Email, person.FullName,
                        Lumora.Core.Application.Features.Branding.BrandingImages.UserAvatarUrl(person.UserId, person.AvatarBlobName)))
                    .ToArray(),
                    departments[pack.Id].Select(share => new OntologyPackSharedDepartment(share.DepartmentId, share.Name, share.MemberCount)).ToArray())
            }
            : pack).ToArray());
    }

    private const int SharingPreview = 3;

    public async Task<Result<IReadOnlyList<OntologyPackResponse>>> ListSharedWithMeAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var result = new List<OntologyPackResponse>();
        foreach (var pack in await packs.ListSharedWithAsync(tenantId, userId, cancellationToken))
            if (pack.CreatedByUserId != userId && pack.ArchivedAt is null)
                result.Add(await OntologyPackAccess.MapForAsync(access, pack, userId, cancellationToken));
        return Result<IReadOnlyList<OntologyPackResponse>>.Success(result);
    }

    // The packs the caller may view, newest first, with one query for their shares.
    private async Task<IReadOnlyList<OntologyPackEntity>> VisibleAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        // Phase 23: the tenant gets the packs that ship with the code before it lists its packs.
        if (systemPacks is not null) await systemPacks.EnsureAsync(tenantId, cancellationToken);
        var rows = await packs.ListAsync(tenantId, cancellationToken);
        if (access.ManagesAll(userId)) return rows;
        var shared = (await packs.ListSharedWithAsync(tenantId, userId, cancellationToken)).Select(pack => pack.Id).ToHashSet();
        return rows.Where(pack => pack.CreatedByUserId == userId || shared.Contains(pack.Id)).ToArray();
    }

    public async Task<Result<OntologyPackResponse>> GetAsync(
        Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        return error is not null
            ? Result<OntologyPackResponse>.Failure(error)
            : Result<OntologyPackResponse>.Success(await OntologyPackAccess.MapForAsync(access, pack!, userId, cancellationToken));
    }

    public async Task<Result<OntologyPackVersionResponse>> GetVersionAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (error is not null) return Result<OntologyPackVersionResponse>.Failure(error);
        var version = await packs.GetVersionAsync(tenantId, packId, versionId, true, cancellationToken);
        return version is null
            ? Result<OntologyPackVersionResponse>.Failure(OntologyErrors.VersionNotFound)
            : Result<OntologyPackVersionResponse>.Success(OntologyPackAccess.MapVersion(pack!, version));
    }

    public async Task<Result<OntologyValidationResponse>> ValidateAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (error is not null) return Result<OntologyValidationResponse>.Failure(error);
        var version = await packs.GetVersionAsync(tenantId, packId, versionId, true, cancellationToken);
        if (version is null) return Result<OntologyValidationResponse>.Failure(OntologyErrors.VersionNotFound);
        var model = OntologyModelCodec.FromVersion(pack!, version);
        // Phase 23: imported types are known while validating, and the imports' own problems are reported.
        var composition = await _composer.ComposeAsync(tenantId, packId, model, cancellationToken);
        var issues = OntologyModelValidator.Validate(composition.Model, OntologyPackAccess.ImplementationKeys(functions))
            .Concat(_composer.WriteIssues(model, composition)).ToArray();
        return Result<OntologyValidationResponse>.Success(OntologyPackAccess.Validation(issues));
    }

    public async Task<Result<string>> ExportAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (error is not null) return Result<string>.Failure(error);
        var version = await packs.GetVersionAsync(tenantId, packId, versionId, true, cancellationToken);
        return version is null
            ? Result<string>.Failure(OntologyErrors.VersionNotFound)
            : Result<string>.Success(OntologyModelCodec.Serialize(
                OntologyModelCodec.ToFile(OntologyModelCodec.FromVersion(pack!, version))));
    }

    public async Task<Result<IReadOnlyList<OntologyPackAgentResponse>>> ListAgentsAsync(Guid tenantId, Guid userId, Guid packId,
        CancellationToken cancellationToken)
    {
        var (_, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (error is not null) return Result<IReadOnlyList<OntologyPackAgentResponse>>.Failure(error);
        return Result<IReadOnlyList<OntologyPackAgentResponse>>.Success((await packs.ListAgentsUsingAsync(tenantId, packId, cancellationToken))
            .Select(agent => new OntologyPackAgentResponse(agent.Id, agent.Name)).ToArray());
    }

    public async Task<Result<IReadOnlyList<SelectableOntologyPackResponse>>> ListSelectableAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var rows = await VisibleAsync(tenantId, userId, cancellationToken);
        return Result<IReadOnlyList<SelectableOntologyPackResponse>>.Success(rows
            .Where(pack => pack.ArchivedAt is null)
            .Select(pack => new SelectableOntologyPackResponse(pack.Id, pack.ApiName, pack.DisplayName,
                pack.Versions.Where(version => version.Status == OntologyPackVersionStatus.Published)
                    .OrderByDescending(version => version.Number).Select(OntologyPackAccess.Summary).ToArray(), pack.SystemKey))
            .Where(pack => pack.PublishedVersions.Count > 0)
            .OrderBy(pack => pack.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }
}
