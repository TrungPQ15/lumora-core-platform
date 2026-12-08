namespace Lumora.Core.Application.Features.Branding;

/// <summary>
/// The public container for tenant logos and profile pictures: anyone with a blob's address can read it, so only
/// images meant to be public go here; every other file stays private behind short-lived links.
/// </summary>
public interface IPublicBlobStorageService
{
    /// <summary>Whether a connection string and a public address are configured.</summary>
    bool IsConfigured { get; }

    /// <summary>Stores a new blob; it is never replaced, so it may be cached for a year.</summary>
    Task UploadAsync(string blobName, byte[] bytes, string contentType, CancellationToken cancellationToken);

    /// <summary>Stores the blob unless one with that name exists (the default logo).</summary>
    Task UploadIfMissingAsync(string blobName, byte[] bytes, string contentType, CancellationToken cancellationToken);

    Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the blob can be read at its public address without a key, as a browser or mail client reads it. False
    /// when the storage account does not allow anonymous access or the address does not answer.
    /// </summary>
    Task<bool> IsPubliclyReadableAsync(string blobName, CancellationToken cancellationToken);
}
