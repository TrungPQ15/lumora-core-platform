using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IPrivateBlobStorageService
{
    Task<BlobUploadResult> UploadAsync(
        Stream content,
        string blobName,
        string contentType,
        CancellationToken cancellationToken);

    Task<Stream> DownloadAsync(
        string containerName,
        string blobName,
        CancellationToken cancellationToken);

    Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken);

    // Replaces the blob's index tags (see BlobIndexTags). Fails when the blob does not exist or the store refuses tags.
    Task SetTagsAsync(string blobName, IReadOnlyDictionary<string, string> tags, CancellationToken cancellationToken);
}