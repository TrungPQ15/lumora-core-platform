using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public interface IOntologyPackCommandService
{
    Task<Result<OntologyPackResponse>> CreateAsync(
        Guid tenantId, Guid userId, CreateOntologyPackRequest request, CancellationToken cancellationToken);

    Task<Result<OntologyPackResponse>> UpdateAsync(
        Guid tenantId, Guid userId, Guid packId, UpdateOntologyPackRequest request, CancellationToken cancellationToken);

    Task<Result> ArchiveAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    Task<Result<OntologyPackVersionResponse>> CreateDraftAsync(
        Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    Task<Result<OntologyPackVersionResponse>> UpdateDraftAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, UpdateOntologyVersionRequest request,
        CancellationToken cancellationToken);

    Task<Result> DiscardDraftAsync(Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken);

    // Creates or replaces a definition in a draft. When the body's API name differs from apiName, the
    // definition is renamed.
    Task<Result<OntologyPackVersionResponse>> UpsertDefinitionAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, OntologyDefinitionKind kind, string apiName,
        JsonElement body, CancellationToken cancellationToken);

    Task<Result<OntologyPackVersionResponse>> DeleteDefinitionAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, OntologyDefinitionKind kind, string apiName,
        CancellationToken cancellationToken);

    Task<Result<OntologyPackVersionResponse>> PublishAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken);

    Task<Result<ImportOntologyResponse>> ImportAsync(
        Guid tenantId, Guid userId, ImportOntologyRequest request, CancellationToken cancellationToken);
}

public sealed class OntologyPackCommandService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    IOntologyFunctionRegistry functions,
    IAuditLogWriter auditLogWriter,
    ILogger<OntologyPackCommandService> logger,
    Lumora.Core.Application.Features.Ontology.Engine.IOntologySourceIndexer sourceIndexer,
    IOntologyModelComposer? composer = null,
    Lumora.Core.Application.Features.Ontology.Engine.IOntologyDatabaseCatalog? databases = null,
    Lumora.Core.Application.Features.Ontology.Engine.IOntologySqlReader? sqlReader = null) : IOntologyPackCommandService
{
    private const int MaxIssuesInMessage = 5;
    private readonly IOntologyModelComposer _composer = composer ?? new OntologyModelComposer(packs);

    public async Task<Result<OntologyPackResponse>> CreateAsync(
        Guid tenantId, Guid userId, CreateOntologyPackRequest request, CancellationToken cancellationToken)
    {
        var header = new OntologyPackHeader(request.ApiName?.Trim() ?? "", request.DisplayName?.Trim() ?? "",
            Normalize(request.Description), request.Visibility, Groups(request.Groups));
        var issues = OntologyModelValidator.ValidateStructure(Empty(header));
        if (issues.Any(IsError)) return Result<OntologyPackResponse>.Failure(Invalid(issues));
        if (!access.CanCreate(userId)) return Result<OntologyPackResponse>.Failure(OntologyErrors.CreateDenied);
        if (await packs.GetByApiNameAsync(tenantId, header.ApiName, cancellationToken) is not null)
            return Result<OntologyPackResponse>.Failure(OntologyErrors.PackApiNameExists);

        var now = DateTime.UtcNow;
        var pack = NewPack(tenantId, userId, header, now);
        packs.Add(pack);
        packs.AddVersion(NewVersion(pack, 1, null, userId, now));
        if (!await packs.SaveChangesAsync(cancellationToken))
            return Result<OntologyPackResponse>.Failure(OntologyErrors.PackApiNameExists);
        await AuditAsync(tenantId, userId, AuditActions.OntologyPackCreated, AuditEntityTypes.OntologyPack, pack.Id,
            new { packId = pack.Id, apiName = pack.ApiName });
        return await ReloadAsync(tenantId, userId, pack.Id, cancellationToken);
    }

    public async Task<Result<OntologyPackResponse>> UpdateAsync(
        Guid tenantId, Guid userId, Guid packId, UpdateOntologyPackRequest request, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologyPackResponse>.Failure(error);
        var header = new OntologyPackHeader(pack!.ApiName, request.DisplayName?.Trim() ?? "",
            Normalize(request.Description), request.Visibility, Groups(request.Groups));
        var issues = OntologyModelValidator.ValidateStructure(Empty(header));
        if (issues.Any(IsError)) return Result<OntologyPackResponse>.Failure(Invalid(issues));
        ApplyHeader(pack, header);
        await packs.SaveChangesAsync(cancellationToken);
        return await ReloadAsync(tenantId, userId, packId, cancellationToken);
    }

    public async Task<Result> ArchiveAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyPackPermission.Delete, cancellationToken);
        if (error is not null) return Result.Failure(error);
        // Agents keep using the versions they selected; an archived pack can no longer be selected or edited.
        pack!.ArchivedAt = pack.UpdatedAt = DateTime.UtcNow;
        await packs.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.OntologyPackArchived, AuditEntityTypes.OntologyPack, packId,
            new { packId });
        return Result.Success();
    }

    public async Task<Result<OntologyPackVersionResponse>> CreateDraftAsync(
        Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologyPackVersionResponse>.Failure(error);
        if (pack!.Versions.Any(version => version.Status == OntologyPackVersionStatus.Draft))
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.DraftExists);

        var now = DateTime.UtcNow;
        var latest = pack.Versions.MaxBy(version => version.Number);
        var draft = NewVersion(pack, (latest?.Number ?? 0) + 1, null, userId, now);
        if (latest is not null)
        {
            // A new draft starts as a copy of the latest version.
            var source = (await packs.GetVersionAsync(tenantId, packId, latest.Id, true, cancellationToken))!;
            draft.OperationalSpec = source.OperationalSpec;
            draft.Imports = [.. source.Imports];
            foreach (var definition in source.Definitions)
                draft.Definitions.Add(NewDefinition(draft, definition.Kind, definition.ApiName,
                    JsonDocument.Parse(definition.Body.RootElement.GetRawText()), now));
        }
        packs.AddVersion(draft);
        pack.UpdatedAt = now;
        if (!await packs.SaveChangesAsync(cancellationToken))
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.DraftExists);
        return Result<OntologyPackVersionResponse>.Success(OntologyPackAccess.MapVersion(pack, draft));
    }

    public async Task<Result<OntologyPackVersionResponse>> UpdateDraftAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, UpdateOntologyVersionRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OperationalSpec?.Length > OntologyLimits.MaxOperationalSpecLength)
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_SPEC_TOO_LONG", $"The operational spec is longer than {OntologyLimits.MaxOperationalSpecLength} characters.", ("max", OntologyLimits.MaxOperationalSpecLength)));
        if (request.Notes?.Length > 2000)
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_NOTES_TOO_LONG", "Notes are longer than 2000 characters."));
        var (pack, draft, error) = await DraftAsync(tenantId, userId, packId, versionId, cancellationToken);
        if (error is not null) return Result<OntologyPackVersionResponse>.Failure(error);
        if (request.Imports is { } imports)
        {
            // Phase 23: names of other packs; whether they exist and fit is reported by validation.
            var names = imports.Select(name => name?.Trim() ?? "").Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > OntologyModelComposer.MaxImports)
                return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_TOO_MANY_IMPORTS", $"A pack imports at most {OntologyModelComposer.MaxImports} packs.", ("max", OntologyModelComposer.MaxImports)));
            if (names.FirstOrDefault(name => !OntologyModelValidator.PackName().IsMatch(name)) is { } invalid)
                return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_IMPORT_NAME_INVALID", $"'{invalid}' is not a pack API name.", ("name", invalid)));
            if (names.Contains(pack!.ApiName, StringComparer.Ordinal))
                return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_IMPORTS_ITSELF", "A pack cannot import itself."));
            draft!.Imports = names;
        }
        draft!.OperationalSpec = string.IsNullOrWhiteSpace(request.OperationalSpec) ? null : request.OperationalSpec;
        draft.Notes = Normalize(request.Notes);
        Touch(pack!, draft);
        await packs.SaveChangesAsync(cancellationToken);
        return Result<OntologyPackVersionResponse>.Success(OntologyPackAccess.MapVersion(pack!, draft));
    }

    public async Task<Result> DiscardDraftAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (pack, draft, error) = await DraftAsync(tenantId, userId, packId, versionId, cancellationToken);
        if (error is not null) return Result.Failure(error);
        packs.RemoveVersion(draft!);
        pack!.UpdatedAt = DateTime.UtcNow;
        await packs.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<OntologyPackVersionResponse>> UpsertDefinitionAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, OntologyDefinitionKind kind, string apiName,
        JsonElement body, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(kind)) return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_DEFINITION_KIND_UNKNOWN", "Unknown definition kind."));
        var parsed = OntologyModelCodec.ParseBody(kind, body, out var parseError);
        if (parsed is null) return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_FILE_UNREADABLE", parseError!, ("detail", parseError!)));
        var issues = OntologyModelValidator.ValidateShape(parsed);
        if (issues.Any(IsError)) return Result<OntologyPackVersionResponse>.Failure(Invalid(issues));
        var (pack, draft, error) = await DraftAsync(tenantId, userId, packId, versionId, cancellationToken);
        if (error is not null) return Result<OntologyPackVersionResponse>.Failure(error);

        var newName = OntologyJson.ApiNameOf(parsed);
        var existing = draft!.Definitions.SingleOrDefault(item => item.Kind == kind && item.ApiName == apiName);
        if (newName != apiName && draft.Definitions.Any(item => item.Kind == kind && item.ApiName == newName))
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.DefinitionExists);
        var now = DateTime.UtcNow;
        if (existing is not null && newName == apiName)
        {
            existing.Body = OntologyModelCodec.ToBody(kind, parsed);
            existing.UpdatedAt = now;
        }
        else
        {
            if (existing is null && draft.Definitions.Count >= OntologyLimits.MaxDefinitions)
                return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.TooManyDefinitions);
            if (existing is not null)
            {
                draft.Definitions.Remove(existing);
                packs.RemoveDefinition(existing);
            }
            var definition = NewDefinition(draft, kind, newName, OntologyModelCodec.ToBody(kind, parsed), now);
            draft.Definitions.Add(definition);
            packs.AddDefinition(definition);
        }
        Touch(pack!, draft);
        if (!await packs.SaveChangesAsync(cancellationToken))
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.DefinitionExists);
        return Result<OntologyPackVersionResponse>.Success(OntologyPackAccess.MapVersion(pack!, draft));
    }

    public async Task<Result<OntologyPackVersionResponse>> DeleteDefinitionAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, OntologyDefinitionKind kind, string apiName,
        CancellationToken cancellationToken)
    {
        var (pack, draft, error) = await DraftAsync(tenantId, userId, packId, versionId, cancellationToken);
        if (error is not null) return Result<OntologyPackVersionResponse>.Failure(error);
        var existing = draft!.Definitions.SingleOrDefault(item => item.Kind == kind && item.ApiName == apiName);
        if (existing is null) return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.DefinitionNotFound);
        draft.Definitions.Remove(existing);
        packs.RemoveDefinition(existing);
        Touch(pack!, draft);
        await packs.SaveChangesAsync(cancellationToken);
        return Result<OntologyPackVersionResponse>.Success(OntologyPackAccess.MapVersion(pack!, draft));
    }

    public async Task<Result<OntologyPackVersionResponse>> PublishAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Manage, cancellationToken);
        if (error is not null) return Result<OntologyPackVersionResponse>.Failure(error);
        var draft = await packs.GetVersionAsync(tenantId, packId, versionId, true, cancellationToken);
        if (draft is null) return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.VersionNotFound);
        if (draft.Status != OntologyPackVersionStatus.Draft)
            return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.VersionNotDraft);

        var model = OntologyModelCodec.FromVersion(pack!, draft);
        var composition = await _composer.ComposeAsync(tenantId, packId, model, cancellationToken);
        var errors = OntologyModelValidator.Validate(composition.Model, OntologyPackAccess.ImplementationKeys(functions))
            .Concat(_composer.WriteIssues(model, composition)).Count(IsError);
        if (errors > 0) return Result<OntologyPackVersionResponse>.Failure(OntologyErrors.PublishBlocked(errors));
        // Phase 23 (P23-D3): the pack's own Sql bindings are checked against their database before anyone reads them.
        if (await ProbeAsync(tenantId, pack!, model, cancellationToken) is { } probeError)
            return Result<OntologyPackVersionResponse>.Failure(probeError);

        var now = DateTime.UtcNow;
        draft.Status = OntologyPackVersionStatus.Published;
        draft.PublishedAt = now;
        draft.PublishedByUserId = userId;
        draft.ContentHash = OntologyModelCodec.ContentHash(model);
        Touch(pack!, draft);
        await packs.SaveChangesAsync(cancellationToken);
        await AuditAsync(tenantId, userId, AuditActions.OntologyVersionPublished, AuditEntityTypes.OntologyPackVersion,
            draft.Id, new { packId, versionId = draft.Id, number = draft.Number, contentHash = draft.ContentHash });
        // Objects follow the newest bindings. The version is published either way; a failed file is marked Failed.
        try
        {
            await sourceIndexer.ReindexPackAsync(tenantId, packId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Re-indexing after publish failed. PackId={PackId}, VersionId={VersionId}", packId, draft.Id);
        }
        return Result<OntologyPackVersionResponse>.Success(OntologyPackAccess.MapVersion(pack!, draft));
    }

    public async Task<Result<ImportOntologyResponse>> ImportAsync(
        Guid tenantId, Guid userId, ImportOntologyRequest request, CancellationToken cancellationToken)
    {
        if (request.Ontology.ValueKind != JsonValueKind.Object)
            return Result<ImportOntologyResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_FILE_NOT_OBJECT", "The ontology file must be a JSON object."));
        if (request.Ontology.GetRawText().Length + (request.Mapping?.GetRawText().Length ?? 0) > OntologyLimits.MaxFileBytes)
            return Result<ImportOntologyResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_FILES_TOO_LARGE", "The ontology files are larger than 2 MiB."));
        var model = OntologyModelCodec.FromFile(request.Ontology, request.Mapping, out var parseError);
        if (model is null) return Result<ImportOntologyResponse>.Failure(OntologyErrors.Invalid("ONTOLOGY_FILE_UNREADABLE", parseError!, ("detail", parseError!)));
        model = model with { Pack = model.Pack with { ApiName = model.Pack.ApiName?.Trim() ?? "" } };
        // Structural problems would break storage and editing, so they block the import; reference problems
        // are reported and fixed in the draft.
        var structure = OntologyModelValidator.ValidateStructure(model);
        if (structure.Any(IsError)) return Result<ImportOntologyResponse>.Failure(Invalid(structure));

        var now = DateTime.UtcNow;
        var pack = await packs.GetByApiNameAsync(tenantId, model.Pack.ApiName, cancellationToken);
        var createdPack = pack is null;
        if (pack is null)
        {
            if (!access.CanCreate(userId)) return Result<ImportOntologyResponse>.Failure(OntologyErrors.CreateDenied);
            pack = NewPack(tenantId, userId, model.Pack, now);
            packs.Add(pack);
        }
        else
        {
            var (_, _, error) = await OntologyPackAccess.AuthorizeAsync(
                packs, access, tenantId, userId, pack.Id, OntologyAccessRequirement.Edit, cancellationToken);
            if (error is not null) return Result<ImportOntologyResponse>.Failure(error);
            if (pack.Versions.Any(version => version.Status == OntologyPackVersionStatus.Draft))
                return Result<ImportOntologyResponse>.Failure(OntologyErrors.DraftExists);
            ApplyHeader(pack, model.Pack);
        }

        var draft = NewVersion(pack, (pack.Versions.Count == 0 ? 0 : pack.Versions.Max(version => version.Number)) + 1,
            model.OperationalSpec, userId, now);
        draft.Imports = [.. model.ImportList.Where(name => name != pack.ApiName).Take(OntologyModelComposer.MaxImports)];
        foreach (var (kind, body) in OntologyModelCodec.Definitions(model))
            draft.Definitions.Add(NewDefinition(draft, kind, OntologyJson.ApiNameOf(body), OntologyModelCodec.ToBody(kind, body), now));
        packs.AddVersion(draft);
        if (!await packs.SaveChangesAsync(cancellationToken))
            return Result<ImportOntologyResponse>.Failure(createdPack ? OntologyErrors.PackApiNameExists : OntologyErrors.DraftExists);
        await AuditAsync(tenantId, userId, AuditActions.OntologyPackImported, AuditEntityTypes.OntologyPack, pack.Id,
            new { packId = pack.Id, versionId = draft.Id, number = draft.Number, definitions = draft.Definitions.Count });
        var issues = OntologyModelValidator.Validate(model, OntologyPackAccess.ImplementationKeys(functions));
        return Result<ImportOntologyResponse>.Success(new ImportOntologyResponse(
            pack.Id, draft.Id, draft.Number, createdPack, OntologyPackAccess.Validation(issues)));
    }

    // Each own Sql binding whose database this tenant may use: every query runs with LIMIT 0 and every mapped column must be
    // there. Bindings naming a database the server does not know are left to the read path, which reports it.
    private async Task<AppError?> ProbeAsync(Guid tenantId, OntologyPackEntity pack, OntologyModel model, CancellationToken cancellationToken)
    {
        if (databases is null || sqlReader is null) return null;
        foreach (var binding in model.Datasources.Where(item => item.Kind == OntologyBackingSourceKind.Sql))
        {
            var database = databases.Resolve(tenantId, binding.Source, pack.SystemKey is not null);
            if (!database.IsSuccess) continue;
            var sources = binding.SqlSources ?? [];
            for (var index = 0; index < sources.Count; index++)
            {
                var columns = await sqlReader.ProbeAsync(database.Value!, sources[index].Query, cancellationToken);
                if (!columns.IsSuccess)
                    return OntologyErrors.Invalid("ONTOLOGY_BINDING_COLUMNS_FAILED", $"{binding.ObjectType} ({sources[index].Name}): {columns.Error!.Message}", ("objectType", binding.ObjectType), ("source", sources[index].Name), ("problem", columns.Error!.Message));
                var names = columns.Value!.ToHashSet(StringComparer.Ordinal);
                var sourceName = index == 0 ? null : sources[index].Name;
                var needed = (binding.Mappings ?? []).Where(mapping => mapping.SourceName == sourceName || index == 0 && mapping.SourceName == sources[0].Name)
                    .SelectMany(mapping => mapping.SourceField.Split('/'))
                    .Concat(sources[index].KeyColumns ?? [])
                    .Concat(index == 0 && binding.TenantField is { } tenant ? [tenant] : []);
                if (needed.FirstOrDefault(column => !names.Contains(column)) is { } missing)
                    return OntologyErrors.Invalid("ONTOLOGY_BINDING_COLUMN_MISSING", $"{binding.ObjectType} ({sources[index].Name}): the database has no column '{missing}'. Columns: {string.Join(", ", names.Take(30))}.", ("objectType", binding.ObjectType), ("source", sources[index].Name), ("column", missing), ("columns", string.Join(", ", names.Take(30))));
            }
        }
        return null;
    }

    private async Task<(OntologyPackEntity? Pack, OntologyPackVersionEntity? Draft, AppError? Error)> DraftAsync(
        Guid tenantId, Guid userId, Guid packId, Guid versionId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return (null, null, error);
        var version = await packs.GetVersionAsync(tenantId, packId, versionId, true, cancellationToken);
        if (version is null) return (null, null, OntologyErrors.VersionNotFound);
        return version.Status == OntologyPackVersionStatus.Draft
            ? (pack, version, null)
            : (null, null, OntologyErrors.VersionNotDraft);
    }

    private async Task<Result<OntologyPackResponse>> ReloadAsync(
        Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        return error is not null
            ? Result<OntologyPackResponse>.Failure(error)
            : Result<OntologyPackResponse>.Success(await OntologyPackAccess.MapForAsync(access, pack!, userId, cancellationToken));
    }

    private static OntologyPackEntity NewPack(Guid tenantId, Guid userId, OntologyPackHeader header, DateTime now) =>
        new()
        {
            TenantId = tenantId,
            ApiName = header.ApiName,
            DisplayName = header.DisplayName.Trim(),
            Description = Normalize(header.Description),
            Visibility = header.Visibility,
            Groups = Groups(header.Groups).ToList(),
            CreatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

    internal static OntologyPackVersionEntity NewVersion(
        OntologyPackEntity pack, int number, string? spec, Guid userId, DateTime now) => new()
        {
            TenantId = pack.TenantId,
            PackId = pack.Id,
            Pack = pack,
            Number = number,
            Status = OntologyPackVersionStatus.Draft,
            OperationalSpec = spec,
            CreatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

    internal static OntologyDefinitionEntity NewDefinition(
        OntologyPackVersionEntity version, OntologyDefinitionKind kind, string apiName, JsonDocument body, DateTime now) => new()
        {
            TenantId = version.TenantId,
            VersionId = version.Id,
            Kind = kind,
            ApiName = apiName,
            Body = body,
            CreatedAt = now,
            UpdatedAt = now
        };

    private static void ApplyHeader(OntologyPackEntity pack, OntologyPackHeader header)
    {
        pack.DisplayName = header.DisplayName.Trim();
        pack.Description = Normalize(header.Description);
        pack.Visibility = header.Visibility;
        pack.Groups = Groups(header.Groups).ToList();
        pack.UpdatedAt = DateTime.UtcNow;
    }

    private static void Touch(OntologyPackEntity pack, OntologyPackVersionEntity version) =>
        pack.UpdatedAt = version.UpdatedAt = DateTime.UtcNow;

    private static OntologyModel Empty(OntologyPackHeader header) => new(header, null, [], [], [], [], [], []);

    private static IReadOnlyList<string> Groups(IReadOnlyList<string>? groups) =>
        (groups ?? []).Select(group => group?.Trim() ?? "").Distinct(StringComparer.Ordinal).ToArray();

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsError(OntologyIssue issue) => issue.Severity == OntologyIssueSeverity.Error;

    private static AppError Invalid(IReadOnlyList<OntologyIssue> issues)
    {
        var errors = issues.Where(IsError).ToArray();
        var shown = errors.Take(MaxIssuesInMessage).Select(issue => $"{issue.Path}: {issue.Message}");
        var more = errors.Length > MaxIssuesInMessage ? $" (+{errors.Length - MaxIssuesInMessage} more)" : "";
        // Model diagnostics for the ontology's author (each issue has its own code in the editor): one code, the count and
        // the first issues as values.
        var text = string.Join(" ", shown) + more;
        return OntologyErrors.Invalid("ONTOLOGY_MODEL_INVALID", text, ("count", errors.Length), ("issues", text));
    }

    private async Task AuditAsync(Guid tenantId, Guid userId, string action, string entityType, Guid entityId, object metadata)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(
                tenantId, userId, action, entityType, entityId, AuditOutcome.Succeeded,
                null, null, null, JsonSerializer.SerializeToDocument(metadata)), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Ontology audit {Action} could not be written for {EntityId}.", action, entityId);
        }
    }
}
