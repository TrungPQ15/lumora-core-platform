using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public static class OntologyErrors
{
    public static readonly AppError PackNotFound = new(
        "ONTOLOGY_PACK_NOT_FOUND", "The ontology pack was not found.", ErrorType.NotFound);
    public static readonly AppError VersionNotFound = new(
        "ONTOLOGY_VERSION_NOT_FOUND", "The ontology pack version was not found.", ErrorType.NotFound);
    public static readonly AppError DefinitionNotFound = new(
        "ONTOLOGY_DEFINITION_NOT_FOUND", "The definition was not found in this version.", ErrorType.NotFound);
    public static readonly AppError PackApiNameExists = new(
        "ONTOLOGY_PACK_API_NAME_EXISTS", "A pack with this API name already exists in this organization.", ErrorType.Conflict);
    public static readonly AppError AccessDenied = new(
        "ONTOLOGY_ACCESS_DENIED", "You do not have the permission this needs on this ontology.", ErrorType.Forbidden);
    public static readonly AppError CreateDenied = new(
        "ONTOLOGY_CREATE_DENIED", "You may not create or import ontologies.", ErrorType.Forbidden);
    public static readonly AppError DefinitionExists = new(
        "ONTOLOGY_DEFINITION_EXISTS", "A definition with this API name already exists in this version.", ErrorType.Conflict);
    public static readonly AppError DraftExists = new(
        "ONTOLOGY_DRAFT_EXISTS", "The pack already has a draft. Publish or discard it first.", ErrorType.Conflict);
    public static readonly AppError VersionNotDraft = new(
        "ONTOLOGY_VERSION_NOT_DRAFT", "Only a draft version can be changed.", ErrorType.Conflict);
    public static readonly AppError PackArchived = new(
        "ONTOLOGY_PACK_ARCHIVED", "The pack is archived.", ErrorType.Conflict);
    public static readonly AppError TooManyDefinitions = new(
        "ONTOLOGY_TOO_MANY_DEFINITIONS", "A version can hold at most 300 definitions.", ErrorType.Validation);
    public static readonly AppError NoPublishedVersion = new(
        "ONTOLOGY_NO_PUBLISHED_VERSION", "The pack has no published version.", ErrorType.Validation);
    public static readonly AppError VersionNotPublished = new(
        "ONTOLOGY_VERSION_NOT_PUBLISHED", "Only a published version of this pack can be selected.", ErrorType.Validation);

    public static readonly AppError PackNotArchived = new("ONTOLOGY_PACK_NOT_ARCHIVED",
        "Archive the pack before deleting its data.", ErrorType.Conflict);

    public static AppError PackInUse(int agents) => new AppError("ONTOLOGY_PACK_IN_USE",
        $"{agents} agent(s) still use this pack. Choose another pack for them first.", ErrorType.Conflict).WithValues(("agents", agents));

    public static AppError Invalid(string message) => new(ErrorCode.VALIDATION_ERROR, message, ErrorType.Validation);
    public static AppError Invalid(string code, string message, params (string Name, object? Value)[] values) =>
        AppError.Validation(code, message, values);

    public static AppError PublishBlocked(int errorCount) => new AppError("ONTOLOGY_PUBLISH_BLOCKED",
        $"The version has {errorCount} validation error(s). Fix them before publishing.", ErrorType.Validation).WithValues(("errorCount", errorCount));
}
