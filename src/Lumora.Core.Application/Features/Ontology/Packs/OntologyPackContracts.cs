using System.Text.Json;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Application.Features.Ontology.Packs;

// Permissions: the earlier product's names (ONTO_VIEW, ONTO_MANAGE, ONTO_PUBLISH, ONTO_DELETE, ONTO_SHARE) the caller holds.
public sealed record OntologyPackAccessResponse(OntologyRole Role, bool CanEdit, bool CanPublish,
    IReadOnlyList<string>? Permissions = null, bool IsOwner = false, bool CanDelete = false, bool CanShare = false);

public static class OntologyPackPermissionNames
{
    public const string View = "ONTO_VIEW";
    public const string Manage = "ONTO_MANAGE";
    public const string Publish = "ONTO_PUBLISH";
    public const string Delete = "ONTO_DELETE";
    public const string Share = "ONTO_SHARE";
}

public sealed record OntologyPackVersionSummary(
    Guid Id,
    int Number,
    OntologyPackVersionStatus Status,
    DateTime CreatedAt,
    DateTime? PublishedAt);

public sealed record OntologyPackResponse(
    Guid Id,
    string ApiName,
    string DisplayName,
    string? Description,
    OntologyVisibility Visibility,
    IReadOnlyList<string> Groups,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? ArchivedAt,
    IReadOnlyList<OntologyPackVersionSummary> Versions,
    OntologyPackAccessResponse Access,
    // Phase 13: the owner (the creator), who has every permission.
    Guid? OwnerUserId = null,
    // Phase 23: set on packs that ship with the code; they are read-only.
    string? SystemKey = null,
    // 2026-11-27: who the pack is shared with (count and the first few), in the list for callers who may share it.
    OntologyPackSharingSummary? Sharing = null);

/// <summary>
/// Who an ontology is shared with: how many people and the first few to show (avatar, name), and the departments
/// (2026-11-27).
/// </summary>
public sealed record OntologyPackSharingSummary(int Count, IReadOnlyList<OntologyPackSharedPerson> People,
    IReadOnlyList<OntologyPackSharedDepartment>? Departments = null);

public sealed record OntologyPackSharedDepartment(Guid DepartmentId, string Name, int MemberCount);

public sealed record OntologyPackSharedPerson(Guid UserId, string Email, string? FullName, string? AvatarUrl);

public sealed record CreateOntologyPackRequest(
    string ApiName,
    string DisplayName,
    string? Description = null,
    OntologyVisibility Visibility = OntologyVisibility.Normal,
    IReadOnlyList<string>? Groups = null);

// The API name is the pack's stable identity and cannot change.
public sealed record UpdateOntologyPackRequest(
    string DisplayName,
    string? Description,
    OntologyVisibility Visibility = OntologyVisibility.Normal,
    IReadOnlyList<string>? Groups = null);

public sealed record OntologyDefinitionsResponse(
    IReadOnlyList<ValueTypeDefinition> ValueTypes,
    IReadOnlyList<ObjectTypeDefinition> ObjectTypes,
    IReadOnlyList<LinkTypeDefinition> LinkTypes,
    IReadOnlyList<ActionTypeDefinition> ActionTypes,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<DatasourceBindingDefinition> Datasources);

public sealed record OntologyPackVersionResponse(
    Guid Id,
    Guid PackId,
    int Number,
    OntologyPackVersionStatus Status,
    string? OperationalSpec,
    string? Notes,
    string? ContentHash,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    DateTime? PublishedAt,
    OntologyDefinitionsResponse Definitions,
    // Phase 23: the packs this version imports (API names).
    IReadOnlyList<string>? Imports = null);

// Imports (Phase 23): null keeps the draft's imports; a list replaces them.
public sealed record UpdateOntologyVersionRequest(string? OperationalSpec, string? Notes, IReadOnlyList<string>? Imports = null);

// CanPublish is false while any Error remains; warnings never block.
public sealed record OntologyValidationResponse(bool CanPublish, IReadOnlyList<OntologyIssue> Issues);

public sealed record ImportOntologyRequest(JsonElement Ontology, JsonElement? Mapping = null);

public sealed record ImportOntologyResponse(
    Guid PackId,
    Guid VersionId,
    int Number,
    bool CreatedPack,
    OntologyValidationResponse Validation);

// Phase 23: an agent that reads the pack (Main: as its main pack; otherwise as an extra pack).
public sealed record OntologyPackAgentResponse(Guid Id, string Name);

public sealed record SelectableOntologyPackResponse(
    Guid PackId,
    string ApiName,
    string DisplayName,
    IReadOnlyList<OntologyPackVersionSummary> PublishedVersions,
    string? SystemKey = null);
