using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Microsoft.Extensions.Configuration;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class ChatAttachmentStorage(IConfiguration configuration) : IChatAttachmentStorage
{
    private BlobClient Blob(string name)
    {
        var connection = configuration[ConfigurationKeys.PrivateBlobConnectionString]
            ?? throw new InvalidOperationException("Private blob storage is not configured.");
        return new BlobServiceClient(connection).GetBlobContainerClient(BlobContainerNames.Private).GetBlobClient(name);
    }

    public string CreateUploadUrl(string blobName, DateTimeOffset expiresAt)
    {
        var blob = Blob(blobName);
        if (!blob.CanGenerateSasUri)
            throw new InvalidOperationException("Chat upload signing requires a configured storage signing credential.");
        var sas = new BlobSasBuilder
        {
            BlobContainerName = BlobContainerNames.Private,
            BlobName = blobName,
            Resource = "b",
            Protocol = SasProtocol.Https,
            ExpiresOn = expiresAt
        };
        sas.SetPermissions(BlobSasPermissions.Create);
        return blob.GenerateSasUri(sas).AbsoluteUri;
    }

    public string CreateReadUrl(string blobName, string fileName, string contentType, DateTimeOffset expiresAt)
    {
        var blob = Blob(blobName);
        if (!blob.CanGenerateSasUri)
            throw new InvalidOperationException("Chat download signing requires a configured storage signing credential.");
        var sas = new BlobSasBuilder
        {
            BlobContainerName = BlobContainerNames.Private,
            BlobName = blobName,
            Resource = "b",
            Protocol = SasProtocol.Https,
            ExpiresOn = expiresAt,
            // The browser saves the file under its own name instead of running it on the storage origin.
            ContentDisposition = $"attachment; filename*=UTF-8''{Uri.EscapeDataString(fileName)}",
            ContentType = contentType,
            CacheControl = "private, no-store"
        };
        sas.SetPermissions(BlobSasPermissions.Read);
        return blob.GenerateSasUri(sas).AbsoluteUri;
    }

    public async Task<ChatBlobProperties?> InspectAsync(string blobName, CancellationToken cancellationToken)
    {
        try
        {
            var result = await Blob(blobName).GetPropertiesAsync(cancellationToken: cancellationToken);
            return new(result.Value.ContentLength, result.Value.ContentType, result.Value.ETag.ToString());
        }
        catch (RequestFailedException error) when (error.Status == 404)
        {
            return null;
        }
    }

    public async Task<byte[]> ReadAsync(string blobName, string etag, long maxBytes, CancellationToken cancellationToken)
    {
        var response = await Blob(blobName).DownloadStreamingAsync(new BlobDownloadOptions
        {
            Conditions = new BlobRequestConditions { IfMatch = new ETag(etag) }
        }, cancellationToken);
        await using var stream = response.Value.Content;
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (result.Length + read > maxBytes)
                throw new InvalidOperationException("Chat attachment exceeded the verified size limit.");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    public async Task<string> ReplaceAsync(string blobName, byte[] bytes, string contentType, string ifMatchETag,
        CancellationToken cancellationToken)
    {
        using var content = new MemoryStream(bytes, writable: false);
        var response = await Blob(blobName).UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
            Conditions = new BlobRequestConditions { IfMatch = new ETag(ifMatchETag) }
        }, cancellationToken);
        return response.Value.ETag.ToString();
    }

    public async Task DeleteAsync(string blobName, CancellationToken cancellationToken)
    {
        try
        {
            await Blob(blobName).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
        }
        catch (RequestFailedException)
        {
            throw new ChatAttachmentStorageException();
        }
    }
}
