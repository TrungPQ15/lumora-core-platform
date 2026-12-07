using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Ontology.Language;
using Lumora.Core.Application.Features.Ontology.Packs;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Ontology.Engine;

public sealed record OntologySourceFileResponse(
    Guid Id,
    string FileName,
    string ContentType,
    long SizeBytes,
    OntologySourceFileStatus Status,
    int ObjectCount,
    int ErrorCount,
    IReadOnlyList<IndexError> Errors,
    DateTime CreatedAt,
    DateTime? IndexedAt);

// A file the latest published version's File bindings read, and whether it has been uploaded.
public sealed record ExpectedSourceResponse(string FileName, IReadOnlyList<string> ObjectTypes, bool Uploaded);

public sealed record OntologySourcesResponse(
    IReadOnlyList<OntologySourceFileResponse> Files,
    IReadOnlyList<ExpectedSourceResponse> Expected,
    IReadOnlyDictionary<string, int> ObjectCounts);

public interface IOntologySourceIndexer
{
    // Re-indexes every source file of the pack with its latest published version; failures are recorded per file.
    Task ReindexPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);
}

public interface IOntologySourceService : IOntologySourceIndexer
{
    // Indexes one queued file; false when nothing waits (background worker).
    Task<bool> IndexNextQueuedAsync(CancellationToken cancellationToken);

    Task<Result<OntologySourcesResponse>> ListAsync(Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken);

    Task<Result<OntologySourceFileResponse>> UploadAsync(
        Guid tenantId, Guid userId, Guid packId, string fileName, byte[] content, CancellationToken cancellationToken);

    Task<Result<OntologySourceFileResponse>> ReindexAsync(
        Guid tenantId, Guid userId, Guid packId, Guid fileId, CancellationToken cancellationToken);

    Task<Result> DeleteAsync(Guid tenantId, Guid userId, Guid packId, Guid fileId, CancellationToken cancellationToken);
}

/// <summary>
/// Source files of a pack: stored in private Blob Storage, parsed with the platform tabular reader and indexed into
/// the object store through the latest published version's File bindings. Indexing is synchronous and bounded;
/// re-uploading a file with the same name replaces its objects in one transaction.
/// </summary>
public sealed class OntologySourceService(
    IOntologyPackRepository packs,
    IOntologySourceFileRepository files,
    IOntologyObjectRepository objects,
    IOntologyAccessService workspaceAccess,
    IPrivateBlobStorageService storage,
    IOntologyActionRepository actionEdits,
    Files.IFileService fileStore,
    IOntologyCallerResolver callers,
    ILogger<OntologySourceService> logger) : IOntologySourceService
{
    public const long MaxFileBytes = 10 * 1024 * 1024;
    // Larger files are indexed by the background worker so the request returns at once (P7-D5).
    public const long InlineIndexBytes = 1024 * 1024;
    // An indexing run that has not finished after this long is claimed again (its worker stopped).
    public static readonly TimeSpan IndexingLease = TimeSpan.FromMinutes(10);
    private static readonly TabularReadOptions ReadOptions = new();

    public async Task<Result<OntologySourcesResponse>> ListAsync(
        Guid tenantId, Guid userId, Guid packId, CancellationToken cancellationToken)
    {
        var (pack, error) = await AuthorizeAsync(tenantId, userId, packId, OntologyAccessRequirement.View, cancellationToken);
        if (error is not null) return Result<OntologySourcesResponse>.Failure(error);
        var stored = await files.ListAsync(tenantId, packId, cancellationToken);
        var latest = await packs.GetLatestPublishedAsync(tenantId, packId, cancellationToken);
        var model = latest is null ? null : OntologyModelCodec.FromVersion(pack!, latest);
        var expected = model is null ? [] : model.Datasources
            .Where(binding => binding.Kind == OntologyBackingSourceKind.File)
            .GroupBy(binding => binding.Source, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ExpectedSourceResponse(group.Key, group.Select(binding => binding.ObjectType).ToArray(),
                stored.Any(file => string.Equals(file.FileName, group.Key, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
        var counts = await objects.CountByTypeAsync(tenantId, packId, cancellationToken);
        // A total of a type whose rows the caller cannot all see would reveal how many are hidden, so it is left out.
        if (model is not null && OntologyObjectSecurity.HasPolicies(model))
        {
            var caller = await callers.ResolveAsync(tenantId, userId, pack!.Id, cancellationToken);
            counts = counts.Where(count => model.ObjectTypes.FirstOrDefault(type => type.ApiName == count.Key) is not { } type ||
                    OntologyObjectSecurity.RowFilters(type, OntologyValues.KindsOf(type, model), caller) is { IsSuccess: true, Value.Count: 0 })
                .ToDictionary(count => count.Key, count => count.Value, StringComparer.Ordinal);
        }
        return Result<OntologySourcesResponse>.Success(new(stored.Select(Map).ToArray(), expected, counts));
    }

    public async Task<Result<OntologySourceFileResponse>> UploadAsync(
        Guid tenantId, Guid userId, Guid packId, string fileName, byte[] content, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName((fileName ?? "").Replace('\\', '/')).Trim();
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var contentType = extension switch
        {
            ".xlsx" => ChatAttachmentRules.ExcelContentType,
            ".csv" => ChatAttachmentRules.CsvContentType,
            _ => null
        };
        if (contentType is null || name.Length is 0 or > 300 || name.Any(char.IsControl))
            return Result<OntologySourceFileResponse>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_SOURCE_FILE_NAME_INVALID", "Upload an .xlsx or .csv file with a name of at most 300 characters."));
        if (content.LongLength is 0 or > MaxFileBytes)
            return Result<OntologySourceFileResponse>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_SOURCE_FILE_SIZE_INVALID", "Source files must be between 1 byte and 10 MiB."));
        if (!ChatAttachmentRules.ValidContent(content, contentType))
            return Result<OntologySourceFileResponse>.Failure(OntologyEngineErrors.Invalid("ONTOLOGY_SOURCE_FILE_TYPE_MISMATCH", "The file content does not match its type."));
        var (pack, error) = await AuthorizeAsync(tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologySourceFileResponse>.Failure(error);

        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var now = DateTime.UtcNow;
        var file = await files.GetByNameAsync(tenantId, packId, name, cancellationToken);
        Guid? replacedFile = null;
        if (file is null)
        {
            file = new OntologySourceFileEntity
            {
                TenantId = tenantId,
                PackId = packId,
                FileName = name,
                UploadedByUserId = userId,
                CreatedAt = now
            };
            files.Add(file);
        }
        if (file.FileId == Guid.Empty || file.File.ContentSha256 != hash)
        {
            // The previous bytes go once the new ones are indexed: their file is released.
            replacedFile = file.FileId == Guid.Empty ? null : file.FileId;
            var stored = await fileStore.StoreAsync(tenantId, userId, FilePurpose.PackSource, name, contentType,
                content, cancellationToken);
            file.FileId = stored.Id;
            file.File = stored;
        }
        file.ContentType = contentType;
        file.SizeBytes = content.LongLength;
        file.UploadedByUserId = userId;
        file.UpdatedAt = now;
        await files.SaveChangesAsync(cancellationToken);
        if (content.LongLength > InlineIndexBytes) await QueueAsync(file, cancellationToken);
        else await IndexAsync(pack!, file, content, cancellationToken);
        if (replacedFile is Guid previous) await fileStore.ReleaseAsync(tenantId, previous, CancellationToken.None);
        return Result<OntologySourceFileResponse>.Success(Map(file));
    }

    public async Task<Result<OntologySourceFileResponse>> ReindexAsync(
        Guid tenantId, Guid userId, Guid packId, Guid fileId, CancellationToken cancellationToken)
    {
        var (pack, error) = await AuthorizeAsync(tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result<OntologySourceFileResponse>.Failure(error);
        var file = await files.GetAsync(tenantId, packId, fileId, cancellationToken);
        if (file is null) return Result<OntologySourceFileResponse>.Failure(OntologyEngineErrors.ObjectNotFound);
        if (file.SizeBytes > InlineIndexBytes) await QueueAsync(file, cancellationToken);
        else await IndexAsync(pack!, file, await ReadAsync(file, cancellationToken), cancellationToken);
        return Result<OntologySourceFileResponse>.Success(Map(file));
    }

    public async Task<Result> DeleteAsync(Guid tenantId, Guid userId, Guid packId, Guid fileId, CancellationToken cancellationToken)
    {
        var (_, error) = await AuthorizeAsync(tenantId, userId, packId, OntologyAccessRequirement.Edit, cancellationToken);
        if (error is not null) return Result.Failure(error);
        var file = await files.GetAsync(tenantId, packId, fileId, cancellationToken);
        if (file is null) return Result.Failure(OntologyEngineErrors.ObjectNotFound);
        await objects.ReplaceForSourceAsync(tenantId, file.Id, [], cancellationToken);
        files.Remove(file);
        await files.SaveChangesAsync(cancellationToken);
        await fileStore.ReleaseAsync(tenantId, file.FileId, CancellationToken.None);
        return Result.Success();
    }

    public async Task ReindexPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null) return;
        foreach (var listed in await files.ListAsync(tenantId, packId, cancellationToken))
        {
            var file = (await files.GetAsync(tenantId, packId, listed.Id, cancellationToken))!;
            if (file.SizeBytes > InlineIndexBytes)
            {
                await QueueAsync(file, cancellationToken);
                continue;
            }
            try
            {
                await IndexAsync(pack, file, await ReadAsync(file, cancellationToken), cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Ontology source re-index failed. PackId={PackId}, SourceFileId={SourceFileId}, ErrorType={ErrorType}",
                    packId, file.Id, exception.GetType().Name);
                await RecordAsync(file, OntologySourceFileStatus.Failed, 0, [new(null, null, "The file could not be read from storage.")], 1, null, cancellationToken);
            }
        }
    }

    // Indexes one queued file; false when nothing waits. Called by the background worker, which owns no user.
    public async Task<bool> IndexNextQueuedAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var file = await files.ClaimNextQueuedAsync(now, now - IndexingLease, cancellationToken);
        if (file is null) return false;
        var pack = await packs.GetAsync(file.TenantId, file.PackId, cancellationToken);
        try
        {
            if (pack is null || pack.ArchivedAt is not null)
                await RecordAsync(file, OntologySourceFileStatus.Failed, 0, [new(null, null, "The pack is no longer active.")], 1, null, cancellationToken);
            else
                await IndexAsync(pack, file, await ReadAsync(file, cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Background indexing failed. PackId={PackId}, SourceFileId={SourceFileId}, ErrorType={ErrorType}",
                file.PackId, file.Id, exception.GetType().Name);
            await RecordAsync(file, OntologySourceFileStatus.Failed, 0, [new(null, null, "The file could not be indexed.")], 1, null, CancellationToken.None);
        }
        return true;
    }

    private async Task QueueAsync(OntologySourceFileEntity file, CancellationToken cancellationToken)
    {
        file.Status = OntologySourceFileStatus.Queued;
        file.UpdatedAt = DateTime.UtcNow;
        await files.SaveChangesAsync(cancellationToken);
    }

    private async Task IndexAsync(OntologyPackEntity pack, OntologySourceFileEntity file, byte[] content, CancellationToken cancellationToken)
    {
        var version = await packs.GetLatestPublishedAsync(file.TenantId, pack.Id, cancellationToken);
        if (version is null)
        {
            await RecordAsync(file, OntologySourceFileStatus.Uploaded, 0,
                [new(null, null, "Publish a version whose datasource bindings name this file to index it.")], 0, null, cancellationToken);
            return;
        }
        var model = OntologyModelCodec.FromVersion(version.Pack, version);
        if (OntologyIndexer.BindingsFor(model, file.FileName).Count == 0)
        {
            await objects.ReplaceForSourceAsync(file.TenantId, file.Id, [], cancellationToken);
            await RecordAsync(file, OntologySourceFileStatus.Indexed, 0,
                [new(null, null, $"No datasource binding of version {version.Number} reads '{file.FileName}'.")], 0, version.Id, cancellationToken);
            return;
        }
        var sheets = TabularDataReader.Read(content, file.FileName, ReadOptions);
        if (!sheets.IsSuccess)
        {
            await RecordAsync(file, OntologySourceFileStatus.Failed, 0, [new(null, null, Describe(sheets.Error))], 1, version.Id, cancellationToken);
            return;
        }
        var result = OntologyIndexer.Index(model, file.FileName, sheets.Value!);
        var now = DateTime.UtcNow;
        var rows = result.Objects.Select(item => new OntologyObjectEntity
        {
            TenantId = file.TenantId,
            PackId = pack.Id,
            ObjectType = item.ObjectType,
            PrimaryKey = item.PrimaryKey,
            Title = item.Title,
            Properties = JsonSerializer.SerializeToDocument(item.Properties),
            SourceFileId = file.Id,
            CreatedAt = now,
            UpdatedAt = now
        }).ToArray();
        List<IndexError> orphaned = [];
        // Edits are read and the rows replaced under the pack's write lock, so an action cannot commit in between.
        await objects.RunWithPackLockAsync(file.TenantId, pack.Id, async token =>
        {
            orphaned = await ApplyEditsAsync(model, file, pack.Id, rows, token);
            await objects.ReplaceForSourceAsync(file.TenantId, file.Id, rows, token);
        }, cancellationToken);
        await RecordAsync(file, OntologySourceFileStatus.Indexed, rows.Length, [.. result.Errors, .. orphaned],
            result.ErrorCount + orphaned.Count, version.Id, cancellationToken);
    }

    // Actions' edits to rows of this file win over the file: they are applied to the new rows. An edit whose row the
    // file no longer has is kept (marked orphaned) and reported, so re-adding the row restores it.
    private async Task<List<IndexError>> ApplyEditsAsync(
        OntologyModel model, OntologySourceFileEntity file, Guid packId, OntologyObjectEntity[] rows, CancellationToken cancellationToken)
    {
        var types = OntologyIndexer.BindingsFor(model, file.FileName).Select(binding => binding.ObjectType).ToArray();
        var edits = await actionEdits.ListEditsAsync(file.TenantId, packId, types, cancellationToken);
        if (edits.Count == 0) return [];
        var byKey = rows.ToDictionary(row => (row.ObjectType, row.PrimaryKey));
        var orphaned = new List<IndexError>();
        foreach (var edit in edits)
        {
            if (!byKey.TryGetValue((edit.ObjectType, edit.PrimaryKey), out var row))
            {
                edit.Orphaned = true;
                if (orphaned.Count < 20)
                    orphaned.Add(new(null, null, $"An action edited {edit.ObjectType} '{edit.PrimaryKey}', which this file no longer has; the edit is kept."));
                continue;
            }
            edit.Orphaned = false;
            var properties = JsonNode.Parse(row.Properties.RootElement.GetRawText())!.AsObject();
            foreach (var (name, value) in JsonNode.Parse(edit.Properties.RootElement.GetRawText())!.AsObject())
                properties[name] = value?.DeepClone();
            row.Properties = JsonSerializer.SerializeToDocument(properties);
            var titleProperty = model.ObjectTypes.First(type => type.ApiName == edit.ObjectType).TitleProperty;
            if (properties[titleProperty] is { } title) row.Title = Actions.OntologyActionPlanner.TextOf(title);
        }
        return orphaned;
    }

    private async Task RecordAsync(
        OntologySourceFileEntity file, OntologySourceFileStatus status, int objectCount, IReadOnlyList<IndexError> errors,
        int errorCount, Guid? versionId, CancellationToken cancellationToken)
    {
        file.Status = status;
        file.ObjectCount = objectCount;
        file.ErrorCount = errorCount;
        file.IndexErrors = errors.Count == 0 ? null : JsonSerializer.SerializeToDocument(errors, JsonOptions);
        file.IndexedVersionId = versionId;
        file.IndexedAt = status == OntologySourceFileStatus.Uploaded ? null : DateTime.UtcNow;
        file.UpdatedAt = DateTime.UtcNow;
        await files.SaveChangesAsync(cancellationToken);
    }

    private async Task<byte[]> ReadAsync(OntologySourceFileEntity file, CancellationToken cancellationToken)
    {
        await using var stream = await storage.DownloadAsync(file.File.BlobContainer, file.File.BlobName, cancellationToken);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length > MaxFileBytes) throw new InvalidDataException("The stored source file is larger than allowed.");
        return buffer.ToArray();
    }


    private async Task<(OntologyPackEntity? Pack, AppError? Error)> AuthorizeAsync(
        Guid tenantId, Guid userId, Guid packId, OntologyAccessRequirement requirement, CancellationToken cancellationToken)
    {
        var pack = await packs.GetAsync(tenantId, packId, cancellationToken);
        if (pack is null) return (null, OntologyErrors.PackNotFound);
        var denied = await workspaceAccess.AuthorizeAsync(pack, userId, requirement, cancellationToken);
        if (denied == OntologyErrors.PackNotFound) return (null, OntologyErrors.PackNotFound);
        if (denied is not null) return (null, denied);
        if (requirement != OntologyAccessRequirement.View && pack.ArchivedAt is not null) return (null, OntologyErrors.PackArchived);
        return (pack, null);
    }

    private static string Describe(string? code) => code switch
    {
        TabularReadErrors.TooManyRows => "The file has more than 50,000 rows in a sheet.",
        TabularReadErrors.TooManyColumns => "The file has more than 200 columns.",
        TabularReadErrors.CellTooLong => "A cell is longer than 4,000 characters.",
        TabularReadErrors.TooLarge => "The file is too large once uncompressed.",
        TabularReadErrors.InvalidEncoding => "The CSV file is not UTF-8.",
        TabularReadErrors.Unsupported => "Only .xlsx and .csv files can be indexed.",
        _ => "The file could not be read as a spreadsheet."
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static OntologySourceFileResponse Map(OntologySourceFileEntity file) => new(
        file.Id, file.FileName, file.ContentType, file.SizeBytes, file.Status, file.ObjectCount, file.ErrorCount,
        file.IndexErrors?.Deserialize<IndexError[]>(JsonOptions) ?? [], file.CreatedAt, file.IndexedAt);
}
