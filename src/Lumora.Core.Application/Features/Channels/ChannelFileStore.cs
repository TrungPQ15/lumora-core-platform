using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Services;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Channels;

/// <summary>
/// Channel files in the stores chat attachments use (2026-12-19): the tenant's private Files, the provider's file
/// staging for files.analyze, and the code interpreter's container for files the agent writes.
/// </summary>
public sealed class ChannelFileStore(
    IFileService files,
    IChatAttachmentStorage storage,
    IPrivateBlobStorageService blobs,
    IProviderFileStagingClient staging,
    IChatGeneratedFileSource generated,
    IAgentProviderResourceCleanupService providerResources,
    ILogger<ChannelFileStore> logger) : IChannelFileStore
{
    public static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(2);

    public Task<FileEntity> StoreAsync(Guid tenantId, Guid userId, string fileName, string contentType, byte[] bytes,
        CancellationToken cancellationToken) =>
        // Photos keep no GPS position, camera or owner details, as in chat (ImageMetadata).
        files.StoreAsync(tenantId, userId, FilePurpose.ChannelAttachment, fileName, contentType,
            ImageMetadata.Strip(bytes, contentType), cancellationToken);

    public async Task DiscardAsync(FileEntity file, CancellationToken cancellationToken)
    {
        foreach (var blobName in file.Artifacts.Select(artifact => artifact.BlobName).OfType<string>().Append(file.BlobName))
        {
            try
            {
                await blobs.DeleteIfExistsAsync(blobName, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("An unsaved channel file could not be removed. FileId={FileId}, ErrorType={ErrorType}",
                    file.Id, exception.GetType().Name);
            }
        }
    }

    public Task<byte[]?> ReadAsync(Guid tenantId, Guid fileId, long maxBytes, CancellationToken cancellationToken) =>
        files.ReadAsync(tenantId, fileId, maxBytes, cancellationToken);

    public (FileEntity File, string UploadUrl) CreateUpload(Guid tenantId, Guid userId, string fileName, string contentType,
        long sizeBytes, DateTimeOffset expiresAt)
    {
        var file = files.CreatePending(tenantId, userId, FilePurpose.ChannelAttachment, fileName, contentType, sizeBytes);
        return (file, storage.CreateUploadUrl(file.BlobName, expiresAt));
    }

    // The checks of a chat upload (AgentChatAttachmentService.VerifyAsync): the size and type granted, the content,
    // then the photo's metadata removed in place, only while nobody changed the blob since it was read.
    public async Task<bool> VerifyUploadAsync(FileEntity file, CancellationToken cancellationToken)
    {
        var properties = await storage.InspectAsync(file.BlobName, cancellationToken);
        if (properties is null ||
            !ChatAttachmentRules.IsValidBlob(file.SizeBytes, file.ContentType, properties.SizeBytes, properties.ContentType))
            return false;
        var bytes = await storage.ReadAsync(file.BlobName, properties.ETag, file.SizeBytes, cancellationToken);
        if (!ChatAttachmentRules.ValidContent(bytes, file.ContentType)) return false;
        var etag = properties.ETag;
        var clean = ImageMetadata.Strip(bytes, file.ContentType);
        if (!ReferenceEquals(clean, bytes))
        {
            etag = await storage.ReplaceAsync(file.BlobName, clean, file.ContentType, properties.ETag, cancellationToken);
            bytes = clean;
        }
        await files.CompleteAsync(file, bytes, etag, cancellationToken);
        return true;
    }

    public ChatAttachmentLink Link(FileEntity file) =>
        ChatAttachmentLinks.Create(storage, file.BlobName, file.Name, file.ContentType);

    public async Task<string?> StageAsync(Guid tenantId, Guid fileId, string fileName, long maxBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await files.ReadAsync(tenantId, fileId, maxBytes, cancellationToken);
            if (bytes is null) return null;
            var result = await staging.UploadAsync(bytes, fileName, cancellationToken);
            if (result.IsSuccess) return result.Value;
            logger.LogWarning("Channel file staging failed. FileId={FileId}, ErrorType={ErrorType}", fileId, result.Error!.Code);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Channel file staging failed. FileId={FileId}, ErrorType={ErrorType}", fileId,
                exception.GetType().Name);
        }
        return null;
    }

    public async Task<byte[]?> DownloadGeneratedAsync(string containerId, string fileId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await generated.DownloadAsync(containerId, fileId, ChannelAttachmentRules.MaxGeneratedBytes, cancellationToken);
            if (result.IsSuccess) return result.Value;
            logger.LogWarning("A file the agent wrote could not be read. ErrorType={ErrorType}", result.Error!.Code);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("A file the agent wrote could not be read. ErrorType={ErrorType}", exception.GetType().Name);
        }
        return null;
    }

    public async Task<IReadOnlyList<AgentChatGeneratedFile>> ListWrittenAsync(string containerId, int maxFiles,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await generated.ListWrittenAsync(containerId, maxFiles, cancellationToken);
            if (result.IsSuccess) return result.Value!;
            logger.LogWarning("The files the agent wrote could not be listed. ErrorType={ErrorType}", result.Error!.Code);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("The files the agent wrote could not be listed. ErrorType={ErrorType}", exception.GetType().Name);
        }
        return [];
    }

    // Runs after the records are deleted, so it is bounded by its own timeout instead of the caller's request: a file
    // or provider copy left behind is only storage, and FileService.ReleaseAsync keeps any file another record uses.
    public async Task ReleaseAsync(IReadOnlyCollection<(Guid TenantId, Guid FileId)> fileIds,
        IReadOnlyCollection<string> providerFileIds, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(CleanupTimeout);
        foreach (var providerFileId in providerFileIds.Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (!await providerResources.DeleteFileAsync(providerFileId, timeout.Token))
                    logger.LogWarning("A staged channel file was not deleted. ErrorType={ErrorType}", "ProviderRejected");
            }
            catch (Exception exception)
            {
                logger.LogWarning("A staged channel file was not deleted. ErrorType={ErrorType}", exception.GetType().Name);
            }
        }
        foreach (var (tenantId, fileId) in fileIds.Distinct())
            await files.ReleaseAsync(tenantId, fileId, timeout.Token);
    }
}
