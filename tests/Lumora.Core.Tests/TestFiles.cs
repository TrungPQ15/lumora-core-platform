using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Infrastructure.Repositories;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lumora.Core.Tests;

// The Files service over a test database; blobs go to the given store (in memory by default).
internal static class TestFiles
{
    public static FileService Service(CoreTestDbContext db, IPrivateBlobStorageService? storage = null) =>
        new(new FileRepository(db), storage ?? new OntologyEngineTests.MemoryBlobStorage(), NullLogger<FileService>.Instance);

    public static FileRepository Repository(CoreTestDbContext db) => new(db);

    // A stored, available file for a row a test builds by hand (every attachment, knowledge entry and pack source
    // points at one; storage facts live only there).
    public static Lumora.Core.Domain.Entities.FileEntity Stored(CoreTestDbContext db, Guid tenantId, string blobName,
        string? etag = "etag", Lumora.Core.Domain.Enums.FilePurpose purpose = Lumora.Core.Domain.Enums.FilePurpose.ChatAttachment,
        string contentType = "application/octet-stream", long sizeBytes = 0)
    {
        var file = new Lumora.Core.Domain.Entities.FileEntity
        {
            TenantId = tenantId,
            Purpose = purpose,
            Name = blobName.Split('/')[^1],
            ContentType = contentType,
            SizeBytes = sizeBytes,
            BlobContainer = "private",
            BlobName = blobName,
            ETag = etag,
            Status = Lumora.Core.Domain.Enums.FileStatus.Available
        };
        db.Add(file);
        return file;
    }
}
