using System.Security.Cryptography;
using System.Text;
using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Files;

/// <summary>Blob names of the target layout; only immutable identifiers, never names, users or sessions.</summary>
public static class FilePaths
{
    public static string Original(Guid tenantId, Guid fileId) =>
        $"{Root(tenantId, fileId)}/{BlobPathSegments.OriginalSegment}";

    // The name is a safe slug made from the artifact's own name (for example a sheet).
    public static string Derived(Guid tenantId, Guid fileId, FileArtifactKind kind, string name) =>
        $"{Root(tenantId, fileId)}/{BlobPathSegments.DerivedSegment}/{kind.ToString().ToLowerInvariant()}/{name}";

    // Phase 15: tenants/{tenantId}/files/{fileId}. Files stored before keep their blob name (with the workspace segment).
    private static string Root(Guid tenantId, Guid fileId) =>
        $"{BlobPathSegments.TenantsSegment}/{tenantId:D}/{BlobPathSegments.FilesSegment}/{fileId:D}";
}

public interface IFileService
{
    // A file whose bytes the browser uploads directly; added to the unit of work, saved by the caller.
    FileEntity CreatePending(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType, long sizeBytes);

    // Marks a verified upload available: hash, ETag and derived artifacts. The caller saves.
    Task CompleteAsync(FileEntity file, byte[] bytes, string? etag, CancellationToken cancellationToken);

    // Stores bytes the API received and returns the available file; added to the unit of work, saved by the caller.
    Task<FileEntity> StoreAsync(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType,
        byte[] bytes, CancellationToken cancellationToken);

    // A file record for bytes uploaded before the Files resource, at their existing blob name (no copy).
    FileEntity Adopt(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType,
        string blobName, byte[] bytes, string? etag);

    // Deletes the file's blobs once no live record points at it, and marks it deleted. True when nothing is left to do
    // (released, already gone, or still in use); false when deletion failed and should be retried. Never throws.
    Task<bool> ReleaseAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);

    // The original bytes of an available file, or null when it is missing, deleted or larger than maxBytes. Callers check access.
    Task<byte[]?> ReadAsync(Guid tenantId, Guid fileId, long maxBytes, CancellationToken cancellationToken);

    // The file's readable derived tables (one CSV per workbook sheet), in sheet order. Callers check access first.
    Task<IReadOnlyList<FileDerivedArtifactEntity>> ListTablesAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);

    // One derived table's CSV bytes, or null when the file has no such readable table.
    // The text extracted from a PDF or Word document, at most maxChars of it; null when there is none.
    Task<(string Text, bool Truncated)?> ReadTextAsync(Guid tenantId, Guid fileId, int maxChars, CancellationToken cancellationToken);

    Task<(FileDerivedArtifactEntity Table, byte[] Bytes)?> ReadTableAsync(
        Guid tenantId, Guid fileId, Guid tableId, CancellationToken cancellationToken);
}

public sealed class FileService(
    IFileRepository files,
    IPrivateBlobStorageService storage,
    ILogger<FileService> logger) : IFileService
{
    public const int MaxDerivedTables = 20;
    private static readonly TabularReadOptions DerivedReadOptions = new();

    public FileEntity CreatePending(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType, long sizeBytes)
    {
        var file = new FileEntity
        {
            TenantId = tenantId,
            UploadedByUserId = userId,
            Purpose = purpose,
            Name = name,
            ContentType = contentType,
            SizeBytes = sizeBytes,
            BlobContainer = BlobContainerNames.Private,
            Status = FileStatus.Pending
        };
        file.BlobName = FilePaths.Original(tenantId, file.Id);
        files.Add(file);
        return file;
    }

    public async Task CompleteAsync(FileEntity file, byte[] bytes, string? etag, CancellationToken cancellationToken)
    {
        file.ContentSha256 = Hash(bytes);
        file.ETag = etag;
        file.SizeBytes = bytes.LongLength;
        file.Status = FileStatus.Available;
        file.AvailableAt = DateTime.UtcNow;
        await DeriveAsync(file, bytes, cancellationToken);
        foreach (var blobName in BlobNames(file))
            await TagAsync(file, blobName, BlobIndexTags.StateAvailable, cancellationToken);
    }

    public async Task<FileEntity> StoreAsync(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType,
        byte[] bytes, CancellationToken cancellationToken)
    {
        var file = CreatePending(tenantId, userId, purpose, name, contentType, bytes.LongLength);
        BlobUploadResult uploaded;
        try
        {
            using var content = new MemoryStream(bytes, writable: false);
            uploaded = await storage.UploadAsync(content, file.BlobName, contentType, cancellationToken);
        }
        catch
        {
            // A failed upload leaves no pending row for the caller's save to write.
            files.Discard(file);
            throw;
        }
        await CompleteAsync(file, bytes, uploaded.ETag, cancellationToken);
        return file;
    }

    public FileEntity Adopt(Guid tenantId, Guid userId, FilePurpose purpose, string name, string contentType,
        string blobName, byte[] bytes, string? etag)
    {
        var file = new FileEntity
        {
            TenantId = tenantId,
            UploadedByUserId = userId,
            Purpose = purpose,
            Name = name,
            ContentType = contentType,
            SizeBytes = bytes.LongLength,
            ContentSha256 = Hash(bytes),
            BlobContainer = BlobContainerNames.Private,
            BlobName = blobName,
            ETag = etag,
            Status = FileStatus.Available,
            AvailableAt = DateTime.UtcNow
        };
        files.Add(file);
        return file;
    }

    public async Task<bool> ReleaseAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken)
    {
        try
        {
            if (await files.IsReferencedAsync(tenantId, fileId, cancellationToken)) return true;
            var file = await files.GetAsync(tenantId, fileId, cancellationToken);
            if (file is null || file.Status == FileStatus.Deleted) return true;
            // Tagged first: a blob whose deletion fails below is still marked safe to delete for a lifecycle rule.
            foreach (var blobName in BlobNames(file))
                await TagAsync(file, blobName, BlobIndexTags.StateReleased, cancellationToken);
            foreach (var artifact in file.Artifacts.Where(artifact => artifact.BlobName is not null))
                await storage.DeleteIfExistsAsync(artifact.BlobName!, cancellationToken);
            await storage.DeleteIfExistsAsync(file.BlobName, cancellationToken);
            file.Status = FileStatus.Deleted;
            file.DeletedAt = DateTime.UtcNow;
            await files.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "File {FileId} could not be released; it stays for a later cleanup.", fileId);
            return false;
        }
    }

    public async Task<byte[]?> ReadAsync(Guid tenantId, Guid fileId, long maxBytes, CancellationToken cancellationToken)
    {
        var file = await files.GetAsync(tenantId, fileId, cancellationToken);
        if (file is null || file.Status != FileStatus.Available || file.SizeBytes > maxBytes) return null;
        await using var download = await storage.DownloadAsync(BlobContainerNames.Private, file.BlobName, cancellationToken);
        using var buffer = new MemoryStream(file.SizeBytes is > 0 and <= int.MaxValue ? (int)file.SizeBytes : 0);
        await download.CopyToAsync(buffer, cancellationToken);
        return buffer.Length > maxBytes ? null : buffer.ToArray();
    }

    public async Task<IReadOnlyList<FileDerivedArtifactEntity>> ListTablesAsync(
        Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
        (await files.ListArtifactsAsync(tenantId, [fileId], cancellationToken))
            .Where(artifact => artifact.Kind == FileArtifactKind.Table && artifact.Status == FileArtifactStatus.Ready &&
                artifact.BlobName is not null)
            .OrderBy(artifact => artifact.CreatedAt).ThenBy(artifact => artifact.Id)
            .ToArray();

    public async Task<(FileDerivedArtifactEntity Table, byte[] Bytes)?> ReadTableAsync(
        Guid tenantId, Guid fileId, Guid tableId, CancellationToken cancellationToken)
    {
        var table = (await ListTablesAsync(tenantId, fileId, cancellationToken)).FirstOrDefault(artifact => artifact.Id == tableId);
        if (table is null) return null;
        // Derived tables sit beside the original in the private container; their size is bounded by the reader limits.
        await using var download = await storage.DownloadAsync(BlobContainerNames.Private, table.BlobName!, cancellationToken);
        using var buffer = new MemoryStream(table.SizeBytes is > 0 and <= int.MaxValue ? (int)table.SizeBytes : 0);
        await download.CopyToAsync(buffer, cancellationToken);
        return (table, buffer.ToArray());
    }

    private static IEnumerable<string> BlobNames(FileEntity file) =>
        file.Artifacts.Where(artifact => artifact.BlobName is not null).Select(artifact => artifact.BlobName!).Prepend(file.BlobName);

    // Index tags serve storage lifecycle rules only: a store without tag support, a refused request or a missing blob
    // never fails the upload or the release.
    private async Task TagAsync(FileEntity file, string blobName, string state, CancellationToken cancellationToken)
    {
        try
        {
            await storage.SetTagsAsync(blobName, new Dictionary<string, string>
            {
                [BlobIndexTags.Purpose] = file.Purpose.ToString(),
                [BlobIndexTags.State] = state
            }, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Blob index tags could not be set. FileId={FileId}, State={State}, ErrorType={ErrorType}",
                file.Id, state, exception.GetType().Name);
        }
    }

    // Spreadsheets get one CSV per sheet; PDF and Word documents their extracted text (Phase 8 P6.2). Problems are
    // recorded on an artifact and never fail the upload.
    private async Task DeriveAsync(FileEntity file, byte[] bytes, CancellationToken cancellationToken)
    {
        if (file.Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || file.Name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
        {
            await DeriveTextAsync(file, bytes, cancellationToken);
            return;
        }
        if (!file.Name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) return;
        var sheets = TabularDataReader.Read(bytes, file.Name, DerivedReadOptions);
        if (!sheets.IsSuccess)
        {
            file.Artifacts.Add(Artifact(file, FileArtifactKind.Table, "workbook", null, 0, FileArtifactStatus.Failed,
                $"The workbook could not be read ({sheets.Error})."));
            return;
        }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in sheets.Value!.Take(MaxDerivedTables))
        {
            var slug = UniqueSlug(sheet.Name, used);
            var csv = Encoding.UTF8.GetBytes(Csv(sheet));
            var blobName = FilePaths.Derived(file.TenantId, file.Id, FileArtifactKind.Table, $"{slug}.csv");
            try
            {
                using var content = new MemoryStream(csv, writable: false);
                await storage.UploadAsync(content, blobName, "text/csv", cancellationToken);
                file.Artifacts.Add(Artifact(file, FileArtifactKind.Table, sheet.Name, blobName, csv.LongLength, FileArtifactStatus.Ready, null));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Derived table {Sheet} of file {FileId} could not be stored.", slug, file.Id);
                file.Artifacts.Add(Artifact(file, FileArtifactKind.Table, sheet.Name, null, 0, FileArtifactStatus.Failed, "The table could not be stored."));
            }
        }
    }

    private async Task DeriveTextAsync(FileEntity file, byte[] bytes, CancellationToken cancellationToken)
    {
        var text = DocumentTextReader.Read(bytes, file.Name);
        if (!text.IsSuccess)
        {
            file.Artifacts.Add(Artifact(file, FileArtifactKind.Text, "text", null, 0, FileArtifactStatus.Failed,
                text.Error == DocumentReadErrors.NoText ? "The document has no extractable text (it may be scanned)." : $"The text could not be read ({text.Error})."));
            return;
        }
        var content = Encoding.UTF8.GetBytes(text.Value!);
        var blobName = FilePaths.Derived(file.TenantId, file.Id, FileArtifactKind.Text, "text.txt");
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            await storage.UploadAsync(stream, blobName, "text/plain; charset=utf-8", cancellationToken);
            file.Artifacts.Add(Artifact(file, FileArtifactKind.Text, "text", blobName, content.LongLength, FileArtifactStatus.Ready, null));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Extracted text of file {FileId} could not be stored.", file.Id);
            file.Artifacts.Add(Artifact(file, FileArtifactKind.Text, "text", null, 0, FileArtifactStatus.Failed, "The text could not be stored."));
        }
    }

    public async Task<(string Text, bool Truncated)?> ReadTextAsync(Guid tenantId, Guid fileId, int maxChars, CancellationToken cancellationToken)
    {
        var artifact = (await files.ListArtifactsAsync(tenantId, [fileId], cancellationToken))
            .FirstOrDefault(item => item.Kind == FileArtifactKind.Text && item.Status == FileArtifactStatus.Ready && item.BlobName is not null);
        if (artifact is null) return null;
        await using var download = await storage.DownloadAsync(BlobContainerNames.Private, artifact.BlobName!, cancellationToken);
        using var reader = new StreamReader(download, Encoding.UTF8);
        var buffer = new char[maxChars + 1];
        var read = await reader.ReadBlockAsync(buffer, cancellationToken);
        return (new string(buffer, 0, Math.Min(read, maxChars)), read > maxChars);
    }

    private static FileDerivedArtifactEntity Artifact(FileEntity file, FileArtifactKind kind, string name, string? blobName, long size,
        FileArtifactStatus status, string? error) => new()
        {
            TenantId = file.TenantId,
            FileId = file.Id,
            Kind = kind,
            Name = name.Length <= 200 ? name : name[..200],
            ContentType = kind == FileArtifactKind.Table ? "text/csv" : "text/plain",
            BlobName = blobName,
            SizeBytes = size,
            Status = status,
            Error = error is null ? null : error.Length <= 500 ? error : error[..500]
        };

    public static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // RFC 4180: fields with commas, quotes or line breaks are quoted, quotes doubled; CRLF line ends.
    public static string Csv(TabularSheet sheet)
    {
        var text = new StringBuilder();
        foreach (var row in sheet.Rows)
        {
            text.AppendJoin(',', row.Select(cell => cell is null ? "" :
                cell.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? $"\"{cell.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : cell));
            text.Append("\r\n");
        }
        return text.ToString();
    }

    public static string UniqueSlug(string name, ISet<string> used)
    {
        var slug = new string(name.Trim().ToLowerInvariant().Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        while (slug.Contains("--", StringComparison.Ordinal)) slug = slug.Replace("--", "-", StringComparison.Ordinal);
        if (slug.Length == 0) slug = "sheet";
        if (slug.Length > 60) slug = slug[..60].Trim('-');
        var candidate = slug;
        for (var index = 2; !used.Add(candidate); index++) candidate = $"{slug}-{index}";
        return candidate;
    }
}
