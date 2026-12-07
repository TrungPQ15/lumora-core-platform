using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Ontology.Engine;

public sealed record ObjectFilterRequest(string Property, OntologyFilterOperator Operator, JsonElement? Value = null);

public sealed record ObjectSortRequest(string Property, bool Descending = false);

public sealed record ObjectAggregateRequest(OntologyAggregateFunction Function, string? Property = null, string? GroupBy = null);

// Follows a link from one object: Link is the link side name as seen from ObjectType (for example "projects" on office).
public sealed record ObjectTraverseRequest(string FromPrimaryKey, string Link);

public sealed record ObjectQueryRequest(
    string ObjectType,
    IReadOnlyList<ObjectFilterRequest>? Filters = null,
    ObjectSortRequest? OrderBy = null,
    int? Limit = null,
    IReadOnlyList<string>? Properties = null,
    ObjectAggregateRequest? Aggregate = null,
    ObjectTraverseRequest? Traverse = null,
    string? After = null);

// ObjectType is set when the request named an interface (the row's own type) or a lookup resolved one.
public sealed record ObjectRowResponse(string PrimaryKey, string? Title, JsonElement Properties, string? ObjectType = null);

public sealed record ObjectAggregateResponse(string? Group, long Count, decimal? Value);

// ObjectType is the type of the returned objects (the link target when traversing). NextAfter pages by primary key
// when the query has no sort.
public sealed record ObjectQueryResponse(
    string ObjectType,
    OntologyBackingSourceKind Source,
    IReadOnlyList<ObjectRowResponse> Objects,
    IReadOnlyList<ObjectAggregateResponse>? Aggregates,
    bool Truncated,
    string? NextAfter);

/// <summary>The pack and published version one definition comes from.</summary>
public sealed record OntologyPackVersionRef(Guid PackId, Guid VersionId);

/// <summary>Which pack versions an object read uses; the pack each type comes from guards its data.</summary>
// TypePacks (Phase 23): the pack an object type outside PackId comes from; its objects are read there and need Viewer there.
// ActionPacks (Phase 25): for an agent with several ontologies, where each action type it may propose is defined.
public sealed record OntologyObjectScope(Guid TenantId, Guid PackId, Guid VersionId, OntologyModel Model,
    IReadOnlyDictionary<string, Guid>? TypePacks = null,
    IReadOnlyDictionary<string, OntologyPackVersionRef>? ActionPacks = null)
{
    public Guid PackOf(string objectType) => TypePacks?.TryGetValue(objectType, out var pack) == true ? pack : PackId;

    public OntologyPackVersionRef ActionPack(string actionType) =>
        ActionPacks?.TryGetValue(actionType, out var origin) == true ? origin : new(PackId, VersionId);
}

public sealed record OntologySystemFilter(string Field, Domain.Interfaces.OntologyFilterOperator Operator, IReadOnlyList<string> Values);

public sealed record OntologySystemRow(string Key, IReadOnlyDictionary<string, JsonNode?> Fields);

/// <summary>A read-only view of a Lumora resource, filtered by the owning feature's visibility rules.</summary>
public interface IOntologySystemSource
{
    string Key { get; }

    // Newest first, at most limit rows the user may see. Filters name source fields; a source may apply some of them in
    // its query to read fewer rows, as long as it never drops a row they would keep (the caller re-applies them all).
    Task<IReadOnlyList<OntologySystemRow>> ReadAsync(
        Guid tenantId, Guid userId, IReadOnlyList<OntologySystemFilter> filters, int limit, CancellationToken cancellationToken);
}

public static class OntologyEngineErrors
{
    public static readonly AppError DataAccessDenied = new("ONTOLOGY_ENGINE_DATA_ACCESS_DENIED",
        "You do not have access to this pack's data. Ask a workspace owner to add you as a viewer.", ErrorType.Forbidden);
    public static readonly AppError ObjectNotFound = new("ONTOLOGY_ENGINE_OBJECT_NOT_FOUND", "The object was not found.", ErrorType.NotFound);
    public static readonly AppError NoPublishedVersion = new("ONTOLOGY_ENGINE_NO_PUBLISHED_VERSION",
        "The pack has no published version to read objects with.", ErrorType.Validation);

    public static AppError PropertyRestricted(string objectType, string property) => new AppError("ONTOLOGY_ENGINE_PROPERTY_RESTRICTED",
        $"'{property}' of '{objectType}' is restricted for your workspace role, so it cannot be filtered, sorted, grouped, " +
        "followed or returned.", ErrorType.Forbidden).WithValues(("property", property), ("objectType", objectType));

    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);
}
