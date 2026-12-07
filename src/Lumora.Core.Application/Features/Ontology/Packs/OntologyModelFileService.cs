using System.Text;
using System.Text.Json;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Audit.Contracts;
using Lumora.Core.Application.Features.Audit.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Packs;

public enum OntologyModelFileKind
{
    Model = 1,
    Mapping = 2
}

public sealed record OntologyModelFileInfo(Guid FileId, string FileName, long SizeBytes, DateTime UploadedAt);

// Phase 13 (P13-D3): the last generation of the operational spec. Status: Generated (written to the working model),
// KeptEdited (the spec had been edited by hand, so it was left as it was) or Cleared (the model was removed).
public sealed record OntologySpecGeneration(DateTime At, string Status, string? SpecSha256, string? ModelSha256, string? MappingSha256);

public static class OntologySpecGenerationStatus
{
    public const string Generated = "Generated";
    public const string KeptEdited = "KeptEdited";
    public const string Cleared = "Cleared";
}

// Phase 12: the ontology's uploaded files and what the last conversion read.
public sealed record OntologyModelFilesResponse(
    OntologyModelFileInfo? Model,
    OntologyModelFileInfo? Mapping,
    OntologyConversionReport? Summary,
    Guid? DraftVersionId,
    OntologyValidationResponse? Validation = null,
    OntologySpecGeneration? SpecGeneration = null);

public interface IOntologyModelFileService
{
    Task<Result<OntologyModelFilesResponse>> GetAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    Task<Result<OntologyModelFilesResponse>> UploadAsync(Guid tenantId, Guid userId, Guid packId, OntologyModelFileKind kind,
        string fileName, byte[] content, CancellationToken cancellationToken);

    Task<Result<OntologyModelFilesResponse>> DeleteAsync(Guid tenantId, Guid userId, Guid packId, OntologyModelFileKind kind,
        CancellationToken cancellationToken);

    // Writes the spec generated from the stored files to the working model, replacing a hand-edited one.
    Task<Result<OntologyModelFilesResponse>> RegenerateSpecAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);
}

/// <summary>
/// Ontologies from uploaded files (Phase 12, P12-D1 to P12-D4): the OWL/Turtle model and the R2RML mapping are stored as
/// Files, converted, and replace the converted parts of the draft (value, object and link types, Sql bindings). Parts
/// edited in Lumora stay: object security policies, writeback, interfaces, actions, functions and automations.
/// </summary>
public sealed class OntologyModelFileService(
    IOntologyPackRepository packs,
    IOntologyAccessService access,
    IOntologyFunctionRegistry functions,
    IFileService fileStore,
    IAuditLogWriter auditLogWriter,
    ILogger<OntologyModelFileService> logger) : IOntologyModelFileService
{
    private const string TurtleContentType = "text/turtle";

    private sealed record Summary(OntologyModelFileInfo? Model, OntologyModelFileInfo? Mapping, OntologyConversionReport? Report,
        OntologySpecGeneration? Spec = null);

    // What a rebuild writes: the converted model, its generated spec and the hashes of the files it came from.
    private sealed record Rebuild(OntologyModel Model, string? Spec, string? ModelSha256, string? MappingSha256, bool ForceSpec = false);

    public async Task<Result<OntologyModelFilesResponse>> GetAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        return error is not null ? Result<OntologyModelFilesResponse>.Failure(error) : Result<OntologyModelFilesResponse>.Success(Map(pack!));
    }

    public async Task<Result<OntologyModelFilesResponse>> UploadAsync(Guid tenantId, Guid userId, Guid packId, OntologyModelFileKind kind,
        string fileName, byte[] content, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(fileName ?? "").Trim();
        if (name.Length is 0 or > 300 || name.Any(char.IsControl) || !name.EndsWith(".ttl", StringComparison.OrdinalIgnoreCase))
            return Fail("ONTOLOGY_TTL_NAME_INVALID", "Upload a Turtle file (.ttl) with a name of at most 300 characters.");
        if (content.LongLength is 0 or > OntologyLimits.MaxFileBytes)
            return Fail("ONTOLOGY_TTL_SIZE_INVALID", "Ontology files must be between 1 byte and 2 MiB.");
        if (!TryDecode(content, out var text))
            return Fail("ONTOLOGY_TTL_NOT_UTF8", "The file is not UTF-8 text.");
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologyModelFilesResponse>.Failure(error);

        string? modelText, mappingText;
        if (kind == OntologyModelFileKind.Model)
        {
            modelText = text;
            mappingText = pack!.MappingFileId is Guid mappingId ? await ReadTextAsync(tenantId, mappingId, cancellationToken) : null;
        }
        else
        {
            if (pack!.ModelFileId is not Guid modelId) return Fail("ONTOLOGY_MODEL_BEFORE_MAPPING", "Upload the ontology model (.ttl) before its mapping.");
            modelText = await ReadTextAsync(tenantId, modelId, cancellationToken);
            if (modelText is null) return Fail("ONTOLOGY_MODEL_UNREADABLE", "The stored ontology model could not be read; upload it again.");
            mappingText = text;
        }

        var converted = OntologyTurtleConverter.Convert(modelText, mappingText, Header(pack));
        if (converted.Error is not null) return Fail("ONTOLOGY_TTL_INVALID", converted.Error, ("detail", converted.Error));

        var now = DateTime.UtcNow;
        var stored = await fileStore.StoreAsync(tenantId, userId,
            kind == OntologyModelFileKind.Model ? FilePurpose.OntologyModel : FilePurpose.OntologyMapping, name, TurtleContentType,
            content, cancellationToken);
        var info = new OntologyModelFileInfo(stored.Id, name, content.LongLength, now);
        var previous = kind == OntologyModelFileKind.Model ? pack.ModelFileId : pack.MappingFileId;
        if (kind == OntologyModelFileKind.Model) pack.ModelFileId = stored.Id;
        else pack.MappingFileId = stored.Id;
        var summary = Read(pack);
        summary = kind == OntologyModelFileKind.Model
            ? summary with { Model = info, Report = converted.Report }
            : summary with { Mapping = info, Report = converted.Report };

        var (draft, saveError) = await ReplaceDraftAsync(pack, Generate(converted, modelText, mappingText), userId, summary, now, cancellationToken);
        if (saveError is not null)
        {
            await fileStore.ReleaseAsync(tenantId, stored.Id, CancellationToken.None);
            return Result<OntologyModelFilesResponse>.Failure(saveError);
        }
        if (previous is Guid replaced) await fileStore.ReleaseAsync(tenantId, replaced, CancellationToken.None);
        await AuditAsync(tenantId, userId, pack.Id, kind, name, converted.Report!);
        return Result<OntologyModelFilesResponse>.Success(Map(pack) with { Validation = Validate(pack, draft!) });
    }

    public async Task<Result<OntologyModelFilesResponse>> DeleteAsync(Guid tenantId, Guid userId, Guid packId, OntologyModelFileKind kind,
        CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologyModelFilesResponse>.Failure(error);
        var released = new List<Guid>();
        var summary = Read(pack!);
        Rebuild rebuild;
        if (kind == OntologyModelFileKind.Mapping)
        {
            if (pack!.MappingFileId is not Guid mappingId) return Result<OntologyModelFilesResponse>.Success(Map(pack));
            if (pack.ModelFileId is not Guid modelId) return Fail("ONTOLOGY_MODEL_MISSING", "The ontology model is missing.");
            var modelText = await ReadTextAsync(tenantId, modelId, cancellationToken);
            if (modelText is null) return Fail("ONTOLOGY_MODEL_UNREADABLE", "The stored ontology model could not be read; upload it again.");
            var converted = OntologyTurtleConverter.Convert(modelText, null, Header(pack));
            if (converted.Error is not null) return Fail("ONTOLOGY_TTL_INVALID", converted.Error, ("detail", converted.Error));
            rebuild = Generate(converted, modelText, null);
            pack.MappingFileId = null;
            released.Add(mappingId);
            summary = summary with { Mapping = null, Report = converted.Report };
        }
        else
        {
            // Without the model nothing converted is left: the converted parts of the draft go, Lumora-edited parts stay.
            if (pack!.ModelFileId is Guid modelId) released.Add(modelId);
            if (pack.MappingFileId is Guid mappingId) released.Add(mappingId);
            if (released.Count == 0) return Result<OntologyModelFilesResponse>.Success(Map(pack));
            pack.ModelFileId = pack.MappingFileId = null;
            rebuild = new Rebuild(new OntologyModel(Header(pack), null, [], [], [], [], [], []), null, null, null);
            summary = new Summary(null, null, null, summary.Spec);
        }
        var (draft, saveError) = await ReplaceDraftAsync(pack, rebuild, userId, summary, DateTime.UtcNow, cancellationToken);
        if (saveError is not null) return Result<OntologyModelFilesResponse>.Failure(saveError);
        foreach (var fileId in released) await fileStore.ReleaseAsync(tenantId, fileId, CancellationToken.None);
        return Result<OntologyModelFilesResponse>.Success(Map(pack) with { Validation = Validate(pack, draft!) });
    }

    public async Task<Result<OntologyModelFilesResponse>> RegenerateSpecAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, _, error) = await OntologyPackAccess.AuthorizeAsync(
            packs, access, tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologyModelFilesResponse>.Failure(error);
        if (pack!.ModelFileId is not Guid modelId) return Fail("ONTOLOGY_MODEL_FIRST", "Upload the ontology model (.ttl) first.");
        var modelText = await ReadTextAsync(tenantId, modelId, cancellationToken);
        var mappingText = pack.MappingFileId is Guid mappingId ? await ReadTextAsync(tenantId, mappingId, cancellationToken) : null;
        if (modelText is null) return Fail("ONTOLOGY_MODEL_UNREADABLE", "The stored ontology model could not be read; upload it again.");
        var converted = OntologyTurtleConverter.Convert(modelText, mappingText, Header(pack));
        if (converted.Error is not null) return Fail("ONTOLOGY_TTL_INVALID", converted.Error, ("detail", converted.Error));
        var (draft, saveError) = await ReplaceDraftAsync(pack, Generate(converted, modelText, mappingText) with { ForceSpec = true }, userId,
            Read(pack) with { Report = converted.Report }, DateTime.UtcNow, cancellationToken);
        if (saveError is not null) return Result<OntologyModelFilesResponse>.Failure(saveError);
        return Result<OntologyModelFilesResponse>.Success(Map(pack) with { Validation = Validate(pack, draft!) });
    }

    private static Rebuild Generate(OntologyConversionResult converted, string modelText, string? mappingText) =>
        new(converted.Model!, OntologySpecGenerator.Generate(converted.Model!, converted.Report), Sha256(modelText),
            mappingText is null ? null : Sha256(mappingText));

    private static string Sha256(string text) =>
        Convert.ToHexStringLower(global::System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    // The converted definitions become the draft's value, object and link types and Sql bindings; everything else is kept.
    // The generated spec replaces the draft's spec unless someone edited it after the last generation (P13-D3).
    private async Task<(OntologyPackVersionEntity? Draft, AppError? Error)> ReplaceDraftAsync(
        OntologyPackEntity pack, Rebuild rebuild, Guid userId, Summary summary, DateTime now, CancellationToken cancellationToken)
    {
        var converted = rebuild.Model;
        var draftId = pack.Versions.FirstOrDefault(version => version.Status == OntologyPackVersionStatus.Draft)?.Id;
        OntologyPackVersionEntity draft;
        OntologyModel existing;
        if (draftId is Guid id)
        {
            draft = (await packs.GetVersionAsync(pack.TenantId, pack.Id, id, true, cancellationToken))!;
            existing = OntologyModelCodec.FromVersion(pack, draft);
        }
        else
        {
            var number = (pack.Versions.Count == 0 ? 0 : pack.Versions.Max(version => version.Number)) + 1;
            // A new draft starts from the latest published version, so Lumora-edited parts carry over.
            var published = pack.Versions.Where(version => version.Status == OntologyPackVersionStatus.Published)
                .OrderByDescending(version => version.Number).FirstOrDefault();
            existing = published is null
                ? new OntologyModel(Header(pack), null, [], [], [], [], [], [])
                : OntologyModelCodec.FromVersion(pack, (await packs.GetVersionAsync(pack.TenantId, pack.Id, published.Id, true, cancellationToken))!);
            draft = OntologyPackCommandService.NewVersion(pack, number, existing.OperationalSpec, userId, now);
            packs.AddVersion(draft);
        }

        var previousTypes = existing.ObjectTypes.ToDictionary(type => type.ApiName, StringComparer.Ordinal);
        var objectTypes = converted.ObjectTypes.Select(type => previousTypes.TryGetValue(type.ApiName, out var before)
            ? type with { Security = before.Security, WritebackEnabled = before.WritebackEnabled, Implements = before.Implements, Icon = before.Icon }
            : type).ToList();
        var bound = converted.Datasources.Select(binding => binding.ObjectType).ToHashSet(StringComparer.Ordinal);
        var typeNames = objectTypes.Select(type => type.ApiName).ToHashSet(StringComparer.Ordinal);
        var datasources = converted.Datasources
            .Concat(existing.Datasources.Where(binding => binding.Kind != OntologyBackingSourceKind.Sql &&
                !bound.Contains(binding.ObjectType) && typeNames.Contains(binding.ObjectType)))
            .ToList();
        var previousSpec = existing.OperationalSpec;
        var untouched = string.IsNullOrWhiteSpace(previousSpec) || Sha256(previousSpec) == summary.Spec?.SpecSha256;
        string? spec;
        string status;
        if (rebuild.ForceSpec || untouched)
        {
            spec = rebuild.Spec;
            status = spec is null ? OntologySpecGenerationStatus.Cleared : OntologySpecGenerationStatus.Generated;
        }
        else
        {
            spec = previousSpec;
            status = OntologySpecGenerationStatus.KeptEdited;
        }
        summary = summary with
        {
            Spec = new OntologySpecGeneration(now, status, rebuild.Spec is null ? null : Sha256(rebuild.Spec), rebuild.ModelSha256, rebuild.MappingSha256)
        };
        draft.OperationalSpec = spec;
        var model = existing with
        {
            OperationalSpec = spec,
            ValueTypes = converted.ValueTypes,
            ObjectTypes = objectTypes,
            LinkTypes = converted.LinkTypes,
            Datasources = datasources
        };

        // Same (kind, API name) rows are updated in place so the unique index never sees a delete and an insert together.
        var current = draft.Definitions.ToDictionary(definition => (definition.Kind, definition.ApiName));
        var kept = new HashSet<(OntologyDefinitionKind, string)>();
        foreach (var (definitionKind, body) in OntologyModelCodec.Definitions(model))
        {
            var apiName = OntologyJson.ApiNameOf(body);
            kept.Add((definitionKind, apiName));
            if (current.TryGetValue((definitionKind, apiName), out var row))
            {
                row.Body = OntologyModelCodec.ToBody(definitionKind, body);
                row.UpdatedAt = now;
                continue;
            }
            var definition = OntologyPackCommandService.NewDefinition(draft, definitionKind, apiName,
                OntologyModelCodec.ToBody(definitionKind, body), now);
            draft.Definitions.Add(definition);
            if (draftId is not null) packs.AddDefinition(definition);
        }
        foreach (var (key, definition) in current.Where(item => !kept.Contains(item.Key)))
        {
            draft.Definitions.Remove(definition);
            packs.RemoveDefinition(definition);
        }
        draft.UpdatedAt = pack.UpdatedAt = now;
        pack.ModelSummary = JsonSerializer.SerializeToDocument(summary, OntologyJson.Options);
        if (!await packs.SaveChangesAsync(cancellationToken)) return (null, OntologyErrors.DraftExists);
        return (draft, null);
    }

    private OntologyValidationResponse Validate(OntologyPackEntity pack, OntologyPackVersionEntity draft) =>
        OntologyPackAccess.Validation(OntologyModelValidator.Validate(OntologyModelCodec.FromVersion(pack, draft),
            OntologyPackAccess.ImplementationKeys(functions)));

    private async Task<string?> ReadTextAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
    {
        var bytes = await fileStore.ReadAsync(tenantId, fileId, OntologyLimits.MaxFileBytes, cancellationToken);
        return bytes is not null && TryDecode(bytes, out var text) ? text : null;
    }

    private static bool TryDecode(byte[] content, out string text)
    {
        try
        {
            var span = content.AsSpan();
            if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) span = span[3..];
            text = new UTF8Encoding(false, true).GetString(span);
            return true;
        }
        catch (DecoderFallbackException)
        {
            text = "";
            return false;
        }
    }

    private static OntologyPackHeader Header(OntologyPackEntity pack) =>
        new(pack.ApiName, pack.DisplayName, pack.Description, pack.Visibility, pack.Groups);

    private static Summary Read(OntologyPackEntity pack) =>
        pack.ModelSummary?.RootElement.Deserialize<Summary>(OntologyJson.Options) ?? new Summary(null, null, null);

    private static OntologyModelFilesResponse Map(OntologyPackEntity pack)
    {
        var summary = Read(pack);
        return new(pack.ModelFileId is null ? null : summary.Model, pack.MappingFileId is null ? null : summary.Mapping,
            pack.ModelFileId is null ? null : summary.Report,
            pack.Versions.FirstOrDefault(version => version.Status == OntologyPackVersionStatus.Draft)?.Id,
            SpecGeneration: summary.Spec);
    }

    private static Result<OntologyModelFilesResponse> Fail(string code, string message, params (string Name, object? Value)[] values) =>
        Result<OntologyModelFilesResponse>.Failure(OntologyErrors.Invalid(code, message, values));

    private async Task AuditAsync(Guid tenantId, Guid userId, Guid packId, OntologyModelFileKind kind, string name, OntologyConversionReport report)
    {
        try
        {
            await auditLogWriter.WriteAsync(new AuditLogEntry(tenantId, userId, AuditActions.OntologyModelFileUploaded,
                AuditEntityTypes.OntologyPack, packId, AuditOutcome.Succeeded, null, null, null,
                JsonSerializer.SerializeToDocument(new
                {
                    packId,
                    kind = kind.ToString(),
                    fileName = name,
                    report.ObjectTypes,
                    report.Properties,
                    report.LinkTypes,
                    report.BoundObjectTypes
                })), CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Audit of an ontology model upload failed. PackId={PackId}", packId);
        }
    }
}
