using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Branding;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lumora.Core.Infrastructure.Features.Branding;

/// <summary>The public container (Storage:PublicBlobConnectionString); see <see cref="IPublicBlobStorageService"/>.</summary>
public sealed class PublicBlobStorageService : IPublicBlobStorageService
{
    // Names carry a new image id on every upload, so a stored image never changes.
    private const string ImageCacheControl = "public, max-age=31536000, immutable";
    // Asks the public address the way a browser does: no key, no storage headers, so a CDN address works too.
    private static readonly HttpClient AnonymousReader = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Lazy<BlobContainerClient>? _container;

    public PublicBlobStorageService(IConfiguration configuration)
    {
        var connection = configuration[ConfigurationKeys.PublicBlobConnectionString];
        if (string.IsNullOrWhiteSpace(connection)) return;
        _container = new(() => new BlobServiceClient(connection).GetBlobContainerClient(BlobContainerNames.Public),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public bool IsConfigured => _container is not null && BrandingImages.PublicBaseUrl is not null;

    public Task UploadAsync(string blobName, byte[] bytes, string contentType, CancellationToken cancellationToken) =>
        UploadCoreAsync(blobName, bytes, contentType, ImageCacheControl, cancellationToken);

    public async Task UploadIfMissingAsync(string blobName, byte[] bytes, string contentType, CancellationToken cancellationToken)
    {
        try
        {
            // The default logo keeps its name, so browsers check it again after a day.
            await UploadCoreAsync(blobName, bytes, contentType, "public, max-age=86400", cancellationToken);
        }
        catch (RequestFailedException error) when (error.Status == 409)
        {
            // Already there.
        }
    }

    public async Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken)
    {
        if (_container is null || !BrandingImages.IsPublic(blobName)) return;
        await _container.Value.GetBlobClient(blobName).DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    public async Task<bool> IsPubliclyReadableAsync(string blobName, CancellationToken cancellationToken)
    {
        if (BrandingImages.PublicUrl(blobName) is not { } url) return false;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await AnonymousReader.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task UploadCoreAsync(string blobName, byte[] bytes, string contentType, string cacheControl,
        CancellationToken cancellationToken)
    {
        if (_container is null) throw new InvalidOperationException("Public blob storage is not configured.");
        if (!BrandingImages.IsPublic(blobName))
            throw new ArgumentException($"Public blob names start with {BrandingImages.PublicPrefix}.", nameof(blobName));
        var container = _container.Value;
        try
        {
            await UploadOnceAsync(container, blobName, bytes, contentType, cacheControl, cancellationToken);
        }
        catch (RequestFailedException error) when (error.ErrorCode == BlobErrorCode.ContainerNotFound)
        {
            // A new storage account: the container is created with read access for single blobs only, so nobody can
            // list it. An account that forbids anonymous access refuses this, and the error reaches the caller.
            await container.CreateIfNotExistsAsync(PublicAccessType.Blob, cancellationToken: cancellationToken);
            await UploadOnceAsync(container, blobName, bytes, contentType, cacheControl, cancellationToken);
        }
    }

    private static async Task UploadOnceAsync(BlobContainerClient container, string blobName, byte[] bytes,
        string contentType, string cacheControl, CancellationToken cancellationToken)
    {
        await using var content = new MemoryStream(bytes, writable: false);
        await container.GetBlobClient(blobName).UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType, CacheControl = cacheControl },
            Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
        }, cancellationToken);
    }

    /// <summary>
    /// Registers the public container and sets where public images are read: Storage:PublicBaseUrl, or the container's
    /// own address (read from the connection string, without a network call).
    /// </summary>
    public static IServiceCollection AddPublicBranding(IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration[ConfigurationKeys.PublicBlobConnectionString];
        var baseUrl = configuration[ConfigurationKeys.PublicBaseUrl];
        if (string.IsNullOrWhiteSpace(baseUrl) && !string.IsNullOrWhiteSpace(connection))
            baseUrl = new BlobServiceClient(connection).GetBlobContainerClient(BlobContainerNames.Public).Uri.AbsoluteUri;
        BrandingImages.UsePublicBaseUrl(string.IsNullOrWhiteSpace(connection) ? null : baseUrl);
        services.AddSingleton<IPublicBlobStorageService>(_ => new PublicBlobStorageService(configuration));
        return services;
    }

    /// <summary>The Lumora mark that emails of a workspace without a logo show, shipped with the platform.</summary>
    public static byte[] DefaultLogo()
    {
        using var stream = typeof(PublicBlobStorageService).Assembly.GetManifestResourceStream(DefaultLogoResource)
            ?? throw new InvalidOperationException("The default logo is missing from the build.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    internal const string DefaultLogoResource = "Lumora.Branding.lumora-logo.png";
}
