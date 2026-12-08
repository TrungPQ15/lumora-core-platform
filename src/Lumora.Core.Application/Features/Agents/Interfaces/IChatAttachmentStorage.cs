using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IChatAttachmentStorage
{
    string CreateUploadUrl(string blobName, DateTimeOffset expiresAt);
    Task<ChatBlobProperties?> InspectAsync(string blobName, CancellationToken cancellationToken);
    Task<byte[]> ReadAsync(string blobName, string etag, long maxBytes, CancellationToken cancellationToken);
    Task DeleteAsync(string blobName, CancellationToken cancellationToken);

    /// <summary>
    /// A read-only HTTPS link to the private blob that expires at <paramref name="expiresAt"/> and makes the browser
    /// save it as <paramref name="fileName"/> with <paramref name="contentType"/>. Test stores that do not need it keep
    /// this default.
    /// </summary>
    string CreateReadUrl(string blobName, string fileName, string contentType, DateTimeOffset expiresAt) =>
        throw new NotSupportedException();

    /// <summary>
    /// Stores <paramref name="bytes"/> in place of the blob, only while it still has <paramref name="ifMatchETag"/>,
    /// and returns the new ETag (2026-12-07: an uploaded image is kept without its metadata). Test stores that do not
    /// need it keep this default.
    /// </summary>
    Task<string> ReplaceAsync(string blobName, byte[] bytes, string contentType, string ifMatchETag,
        CancellationToken cancellationToken) => throw new NotSupportedException();
}
