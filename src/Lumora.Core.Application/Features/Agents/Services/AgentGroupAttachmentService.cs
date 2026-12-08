using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentGroupAttachmentService(
    IAgentGroupAttachmentRepository attachments,
    IChatAttachmentStorage storage,
    IFileService files,
    IUnitOfWork unitOfWork,
    ILogger<AgentGroupAttachmentService> logger,
    IAgentProviderResourceCleanupService? providerResources = null) : IAgentGroupAttachmentService
{
    public const int DraftCleanupBatch = 20;

    public async Task<Result<ChatAttachmentUploadResponse>> CreateAsync(
        Guid tenantId, Guid userId, Guid groupId, CreateAgentGroupAttachmentRequest request,
        CancellationToken cancellationToken)
    {
        if (!ChatAttachmentRules.IsValidRequest(request.FileName, request.ContentType, request.SizeBytes))
            return Result<ChatAttachmentUploadResponse>.Failure(AgentChatErrors.InvalidAttachment);
        if (!await attachments.GroupExistsForOwnerAsync(groupId, tenantId, userId, cancellationToken))
            return Result<ChatAttachmentUploadResponse>.Failure(AgentGroupErrors.NotFound);
        if (request.ConversationId is Guid conversationId)
        {
            var status = await attachments.GetConversationStatusAsync(
                conversationId, groupId, tenantId, userId, cancellationToken);
            if (status is null) return Result<ChatAttachmentUploadResponse>.Failure(AgentGroupErrors.ConversationNotFound);
            if (status != AgentChatSessionStatus.Active)
                return Result<ChatAttachmentUploadResponse>.Failure(AgentGroupErrors.ConversationReadOnly);
        }
        await MarkAndCleanAsync(await attachments.ListAbandonedDraftsAsync(
            tenantId, userId, groupId, DateTime.UtcNow, DraftCleanupBatch, cancellationToken), cancellationToken);
        var attachment = new AgentGroupAttachmentEntity
        {
            TenantId = tenantId,
            UserId = userId,
            GroupId = groupId,
            ConversationId = request.ConversationId,
            FileName = request.FileName.Trim(),
            ContentType = request.ContentType,
            SizeBytes = request.SizeBytes,
            UploadExpiresAt = DateTime.UtcNow.Add(ChatAttachmentRules.UploadLifetime)
        };
        var file = files.CreatePending(tenantId, userId,
            FilePurpose.GroupAttachment, attachment.FileName, attachment.ContentType, attachment.SizeBytes);
        attachment.FileId = file.Id;
        attachment.File = file;
        var url = storage.CreateUploadUrl(file.BlobName, new DateTimeOffset(attachment.UploadExpiresAt));
        await attachments.AddAsync(attachment, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<ChatAttachmentUploadResponse>.Success(new(attachment.Id, url, attachment.UploadExpiresAt));
    }

    public async Task<Result<ChatAttachmentResponse>> VerifyAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!await attachments.GroupExistsForOwnerAsync(groupId, tenantId, userId, cancellationToken))
            return Result<ChatAttachmentResponse>.Failure(AgentGroupErrors.NotFound);
        var item = await attachments.GetForOwnerAsync(attachmentId, tenantId, userId, groupId, cancellationToken);
        if (item is null || item.DeletedAt is not null)
            return Result<ChatAttachmentResponse>.Failure(AgentChatErrors.AttachmentNotFound);
        if (item.Status is AgentChatAttachmentStatus.Verified or AgentChatAttachmentStatus.Attached)
            return Result<ChatAttachmentResponse>.Success(AgentGroupMapping.Attachment(item));
        if (item.UploadExpiresAt.Add(ChatAttachmentRules.VerifyGrace) < DateTime.UtcNow)
            return Result<ChatAttachmentResponse>.Failure(AgentChatErrors.InvalidAttachment);
        var properties = await storage.InspectAsync(item.File.BlobName, cancellationToken);
        if (properties is null ||
            !ChatAttachmentRules.IsValidBlob(item.SizeBytes, item.ContentType, properties.SizeBytes, properties.ContentType))
            return Result<ChatAttachmentResponse>.Failure(AgentChatErrors.InvalidAttachment);
        var bytes = await storage.ReadAsync(item.File.BlobName, properties.ETag, item.SizeBytes, cancellationToken);
        if (!ChatAttachmentRules.ValidContent(bytes, item.ContentType))
            return Result<ChatAttachmentResponse>.Failure(AgentChatErrors.InvalidAttachment);
        // 2026-12-07: photos keep no GPS position, camera or owner details (ImageMetadata); the stripped bytes replace
        // the upload, only if nobody changed the blob since it was read.
        var etag = properties.ETag;
        var clean = ImageMetadata.Strip(bytes, item.ContentType);
        if (!ReferenceEquals(clean, bytes))
        {
            etag = await storage.ReplaceAsync(item.File.BlobName, clean, item.ContentType, properties.ETag,
                cancellationToken);
            bytes = clean;
            item.SizeBytes = clean.LongLength;
        }
        item.Status = AgentChatAttachmentStatus.Verified;
        item.VerifiedAt = DateTime.UtcNow;
        await files.CompleteAsync(item.File, bytes, etag, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<ChatAttachmentResponse>.Success(AgentGroupMapping.Attachment(item));
    }

    public async Task<Result<ChatAttachmentContent>> DownloadAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var (item, error) = await ReadableAsync(tenantId, userId, groupId, attachmentId, cancellationToken);
        if (item is null) return Result<ChatAttachmentContent>.Failure(error!);
        return Result<ChatAttachmentContent>.Success(new(
            await storage.ReadAsync(item.File.BlobName, item.File.ETag!, item.SizeBytes, cancellationToken),
            item.FileName, item.ContentType));
    }

    public async Task<Result<ChatAttachmentLink>> LinkAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var (item, error) = await ReadableAsync(tenantId, userId, groupId, attachmentId, cancellationToken);
        if (item is null) return Result<ChatAttachmentLink>.Failure(error!);
        if (await storage.InspectAsync(item.File.BlobName, cancellationToken) is not { } blob || blob.ETag != item.File.ETag)
            return Result<ChatAttachmentLink>.Failure(AgentChatErrors.AttachmentNotFound);
        return Result<ChatAttachmentLink>.Success(ChatAttachmentLinks.Create(storage, item.File.BlobName, item.FileName, item.ContentType));
    }

    // A file the user owns, uploaded and verified, in a conversation the user still has (or not yet in one).
    private async Task<(AgentGroupAttachmentEntity? Item, AppError? Error)> ReadableAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!await attachments.GroupExistsForOwnerAsync(groupId, tenantId, userId, cancellationToken))
            return (null, AgentGroupErrors.NotFound);
        var item = await attachments.GetForOwnerAsync(attachmentId, tenantId, userId, groupId, cancellationToken);
        if (item is null || item.DeletedAt is not null || item.File.ETag is null ||
            item.Status is not (AgentChatAttachmentStatus.Verified or AgentChatAttachmentStatus.Attached))
            return (null, AgentChatErrors.AttachmentNotFound);
        if (item.ConversationId is Guid conversationId && await attachments.GetConversationStatusAsync(
                conversationId, groupId, tenantId, userId, cancellationToken) is null)
            return (null, AgentChatErrors.AttachmentNotFound);
        return (item, null);
    }

    public async Task<Result> DeleteAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid attachmentId, CancellationToken cancellationToken)
    {
        if (!await attachments.GroupExistsForOwnerAsync(groupId, tenantId, userId, cancellationToken))
            return Result.Failure(AgentGroupErrors.NotFound);
        var item = await attachments.GetForOwnerAsync(attachmentId, tenantId, userId, groupId, cancellationToken);
        if (item is null || item.MessageId is not null) return Result.Failure(AgentChatErrors.AttachmentNotFound);
        await MarkAndCleanAsync([item], cancellationToken);
        return Result.Success();
    }

    public async Task<Result<IReadOnlyList<AgentGroupAttachmentEntity>>> PrepareAsync(
        Guid tenantId, Guid userId, Guid groupId, Guid? conversationId, IReadOnlyList<Guid>? attachmentIds,
        CancellationToken cancellationToken)
    {
        var ids = attachmentIds ?? [];
        if (!ChatAttachmentRules.IsValidSelection(ids))
            return Result<IReadOnlyList<AgentGroupAttachmentEntity>>.Failure(AgentChatErrors.InvalidAttachment);
        if (ids.Count == 0) return Result<IReadOnlyList<AgentGroupAttachmentEntity>>.Success([]);
        var found = (await attachments.ListForOwnerAsync(ids, tenantId, userId, groupId, cancellationToken))
            .ToDictionary(item => item.Id);
        var result = new List<AgentGroupAttachmentEntity>(ids.Count);
        foreach (var id in ids)
        {
            if (!found.TryGetValue(id, out var item) || item.Status != AgentChatAttachmentStatus.Verified ||
                item.DeletedAt is not null || item.MessageId is not null || item.File.ETag is null ||
                (item.ConversationId is not null && item.ConversationId != conversationId))
                return Result<IReadOnlyList<AgentGroupAttachmentEntity>>.Failure(AgentChatErrors.InvalidAttachment);
            result.Add(item);
        }
        return Result<IReadOnlyList<AgentGroupAttachmentEntity>>.Success(result);
    }

    public async Task DeleteForConversationsAsync(
        Guid tenantId, Guid groupId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken)
    {
        if (conversationIds.Count == 0) return;
        await MarkAndCleanAsync(await attachments.ListForConversationsAsync(
            tenantId, groupId, conversationIds, cancellationToken), cancellationToken);
    }

    public async Task DeleteForGroupAsync(Guid tenantId, Guid groupId, CancellationToken cancellationToken) =>
        await MarkAndCleanAsync(await attachments.ListForGroupAsync(tenantId, groupId, cancellationToken), cancellationToken);

    /// <summary>Hides files first, then removes blobs; failed removals stay pending for a later cleanup pass.</summary>
    private async Task MarkAndCleanAsync(IReadOnlyList<AgentGroupAttachmentEntity> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0) return;
        var now = DateTime.UtcNow;
        foreach (var item in items)
        {
            item.DeletedAt ??= now;
            item.Status = AgentChatAttachmentStatus.Deleted;
            item.CleanupPending = true;
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);
        foreach (var item in items)
        {
            try
            {
                // A copy staged for file analysis goes first; a failure keeps the attachment pending for the retry.
                var unstaged = item.ProviderFileId is not { } staged || providerResources is null ||
                    await providerResources.DeleteFileAsync(staged, cancellationToken);
                if (unstaged)
                {
                    item.ProviderFileId = null;
                    item.ProviderFileStagedAt = null;
                }
                var released = await files.ReleaseAsync(item.TenantId, item.FileId, cancellationToken);
                // An unexpired upload grant could still recreate the blob, so keep it pending until expiry.
                item.CleanupPending = !released || !unstaged || item.UploadExpiresAt > DateTime.UtcNow;
            }
            catch (OperationCanceledException) { throw; }
            catch (IOException error)
            {
                logger.LogWarning("Group chat attachment cleanup failed. AttachmentId={AttachmentId}, ErrorType={ErrorType}",
                    item.Id, error.GetType().Name);
            }
            item.CleanupAttempts++;
        }
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

}
