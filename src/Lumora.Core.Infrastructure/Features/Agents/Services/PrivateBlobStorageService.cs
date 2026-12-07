using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Microsoft.Extensions.Configuration;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class PrivateBlobStorageService : IPrivateBlobStorageService
{
    private readonly IConfiguration _configuration;
    private readonly Lazy<BlobServiceClient> _client;

    public PrivateBlobStorageService(IConfiguration configuration)
    {
        _configuration = configuration;
        _client = new Lazy<BlobServiceClient>(
            () => new BlobServiceClient(GetRequiredConnectionString()),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public async Task<BlobUploadResult> UploadAsync(
        Stream content,
        string blobName,
        string contentType,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);

        var container = _client.Value.GetBlobContainerClient(BlobContainerNames.Private);
        var blob = container.GetBlobClient(blobName);
        await blob.UploadAsync(
            content,
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
                Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
            },
            cancellationToken);

        var properties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken);
        return new BlobUploadResult(
            BlobContainerNames.Private,
            blobName,
            properties.Value.ContentLength,
            properties.Value.ETag.ToString());
    }

    public async Task<Stream> DownloadAsync(
        string containerName,
        string blobName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);

        if (!string.Equals(containerName, BlobContainerNames.Private, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Only files in the private container can be downloaded.");
        }

        var container = _client.Value.GetBlobContainerClient(BlobContainerNames.Private);
        var blob = container.GetBlobClient(blobName);
        var download = await blob.DownloadStreamingAsync(cancellationToken: cancellationToken);
        return download.Value.Content;
    }

    public async Task DeleteIfExistsAsync(string blobName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        var container = _client.Value.GetBlobContainerClient(BlobContainerNames.Private);
        await container.DeleteBlobIfExistsAsync(
            blobName,
            DeleteSnapshotsOption.IncludeSnapshots,
            cancellationToken: cancellationToken);
    }

    public async Task SetTagsAsync(string blobName, IReadOnlyDictionary<string, string> tags, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobName);
        ArgumentNullException.ThrowIfNull(tags);
        var container = _client.Value.GetBlobContainerClient(BlobContainerNames.Private);
        await container.GetBlobClient(blobName).SetTagsAsync(new Dictionary<string, string>(tags), cancellationToken: cancellationToken);
    }

    private string GetRequiredConnectionString()
    {
        return _configuration[ConfigurationKeys.PrivateBlobConnectionString]
            ?? throw new InvalidOperationException(
                $"Configuration value '{ConfigurationKeys.PrivateBlobConnectionString}' is required for private blob uploads.");
    }
}