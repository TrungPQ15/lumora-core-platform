using System.Collections.Concurrent;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentChatAttachmentService(
    IAgentRepository agents,
    IAgentChatSessionRepository sessions,
    IAgentChatAttachmentRepository attachments,
    IChatAttachmentStorage storage,
    IAgentProviderResourceCleanupService providerResources,
    IFileService files,
    IFileRepository fileRepository,
    IUnitOfWork unitOfWork,
    ILogger<AgentChatAttachmentService> logger) : IAgentChatAttachmentService
{
    // External cleanup runs a few deletions at a time and is bounded so a slow provider cannot hold a request forever.
    public const int CleanupConcurrency = 4;
    public static readonly TimeSpan CleanupTimeout = TimeSpan.FromMinutes(2);
    private const int CleanupSaveAttempts = 3;

    public const long ImageLimit = ChatAttachmentRules.ImageLimit;
    public const long DocumentLimit = ChatAttachmentRules.DocumentLimit;

    public async Task<Result<ChatAttachmentUploadResponse>> CreateAsync(
        Guid tenantId, Guid userId, Guid agentId, CreateChatAttachmentRequest request, CancellationToken cancellationToken)
    {
        if (!ChatAttachmentRules.IsValidRequest(request.FileName, request.ContentType, request.SizeBytes))
            return Result<ChatAttachmentUploadResponse>.Failure(AgentChatErrors.InvalidAttachment);
        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null) return Result<ChatAttachmentUploadResponse>.Failure(AgentErrors.NotFound);
        if (agent.Status == AgentStatus.Archived)
            return Result<ChatAttachmentUploadResponse>.Failure(AgentErrors.InvalidState);
        if (request.SessionId is Guid sessionId)
        {
            var session = await sessions.GetByIdForTenantUserAndAgentAsync(
                sessionId, tenantId, userId, agentId, cancellationToken, false);
            if (session is null) return Result<ChatAttachmentUploadResponse>.Failure(AgentChatErrors.SessionNotFound);
            if (session.Status != AgentChatSessionStatus.Active)
                return Result<ChatAttachmentUploadResponse>.Failure(AgentChatErrors.SessionReadOnly);
        }
        var attachment = new AgentChatAttachmentEntity
        {
            TenantId = tenantId,
            UserId = userId,
            AgentId = agentId,
            SessionId = request.SessionId,
            FileName = request.FileName.Trim(),
            ContentType = request.ContentType,
            SizeBytes = request.SizeBytes,
            UploadExpiresAt = DateTime.UtcNow.Add(ChatAttachmentRules.UploadLifetime)
        };
        // One Files record at the tenant path holds the bytes; the attachment relates it to the thread.
        var file = files.CreatePending(tenantId, userId, FilePurpose.ChatAttachment,
            attachment.FileName, attachment.ContentType, attachment.SizeBytes);
        attachment.FileId = file.Id;
        attachment.File = file;
        var url = storage.CreateUploadUrl(file.BlobName, new DateTimeOffset(attachment.UploadExpiresAt));
        await attachments.AddAsync(attachment, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<ChatAttachmentUploadResponse>.Success(new(attachment.Id, url, attachment.UploadExpiresAt));
    }

    public async Task<Result<ChatAttachmentResponse>> VerifyAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        var item = await attachments.GetForOwnerAsync(id, tenantId, userId, agentId, cancellationToken);
        if (item is null || item.DeletedAt is not null)
            return Result<ChatAttachmentResponse>.Failure(AgentChatErrors.AttachmentNotFound);
        if (item.Status is AgentChatAttachmentStatus.Verified or AgentChatAttachmentStatus.Attached)
            return Result<ChatAttachmentResponse>.Success(Response(item));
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
        // The file records the ETag, the server hash and the derived artifacts.
        await files.CompleteAsync(item.File, bytes, etag, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result<ChatAttachmentResponse>.Success(Response(item));
    }

    public async Task<Result<IReadOnlyList<PreparedChatAttachment>>> PrepareAsync(
        SendAgentChatMessageCommand command, CancellationToken cancellationToken)
    {
        var ids = command.AttachmentIds ?? [];
        if (!ChatAttachmentRules.IsValidSelection(ids))
            return Result<IReadOnlyList<PreparedChatAttachment>>.Failure(AgentChatErrors.InvalidAttachment);
        var result = new List<PreparedChatAttachment>();
        foreach (var id in ids)
        {
            var item = await attachments.GetForOwnerAsync(id, command.TenantId, command.UserId, command.AgentId, cancellationToken);
            if (item is null || item.Status != AgentChatAttachmentStatus.Verified || item.DeletedAt is not null ||
                item.MessageId is not null || item.File.ETag is null ||
                (item.SessionId is not null && item.SessionId != command.SessionId))
                return Result<IReadOnlyList<PreparedChatAttachment>>.Failure(AgentChatErrors.InvalidAttachment);
            var bytes = await storage.ReadAsync(item.File.BlobName, item.File.ETag, item.SizeBytes, cancellationToken);
            result.Add(new(item, new(bytes, item.FileName, item.ContentType)));
        }
        return Result<IReadOnlyList<PreparedChatAttachment>>.Success(result);
    }

    public async Task<Result<ChatAttachmentContent>> DownloadAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await ReadableAsync(tenantId, userId, agentId, id, cancellationToken) is not { } item)
            return Result<ChatAttachmentContent>.Failure(AgentChatErrors.AttachmentNotFound);
        return Result<ChatAttachmentContent>.Success(new(
            await storage.ReadAsync(item.File.BlobName, item.File.ETag!, item.SizeBytes, cancellationToken), item.FileName, item.ContentType));
    }

    public async Task<Result<IReadOnlyList<ChatAttachmentTableResponse>>> ListTablesAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await ReadableAsync(tenantId, userId, agentId, id, cancellationToken) is not { } item)
            return Result<IReadOnlyList<ChatAttachmentTableResponse>>.Failure(AgentChatErrors.AttachmentNotFound);
        var tables = await files.ListTablesAsync(tenantId, item.FileId, cancellationToken);
        return Result<IReadOnlyList<ChatAttachmentTableResponse>>.Success(
            tables.Select(table => new ChatAttachmentTableResponse(table.Id, table.Name, table.SizeBytes)).ToArray());
    }

    public const int PreviewChars = 20_000;

    public async Task<Result<ChatAttachmentTextResponse>> PreviewTextAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await ReadableAsync(tenantId, userId, agentId, id, cancellationToken) is not { } item)
            return Result<ChatAttachmentTextResponse>.Failure(AgentChatErrors.AttachmentNotFound);
        var text = await files.ReadTextAsync(tenantId, item.FileId, PreviewChars, cancellationToken);
        return text is { } found
            ? Result<ChatAttachmentTextResponse>.Success(new(found.Text, found.Truncated))
            : Result<ChatAttachmentTextResponse>.Failure(AgentChatErrors.AttachmentNotFound);
    }

    public async Task<Result<ChatAttachmentContent>> DownloadTableAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, Guid tableId, CancellationToken cancellationToken)
    {
        if (await ReadableAsync(tenantId, userId, agentId, id, cancellationToken) is not { } item ||
            await files.ReadTableAsync(tenantId, item.FileId, tableId, cancellationToken) is not { } table)
            return Result<ChatAttachmentContent>.Failure(AgentChatErrors.AttachmentNotFound);
        return Result<ChatAttachmentContent>.Success(new(table.Bytes, TableFileName(item.FileName, table.Table.Name), "text/csv"));
    }

    public async Task<Result<ChatAttachmentLink>> LinkAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        if (await ReadableAsync(tenantId, userId, agentId, id, cancellationToken) is not { } item ||
            await storage.InspectAsync(item.File.BlobName, cancellationToken) is not { } blob || blob.ETag != item.File.ETag)
            return Result<ChatAttachmentLink>.Failure(AgentChatErrors.AttachmentNotFound);
        return Result<ChatAttachmentLink>.Success(ChatAttachmentLinks.Create(storage, item.File.BlobName, item.FileName, item.ContentType));
    }

    public async Task<Result<ChatAttachmentLink>> TableLinkAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, Guid tableId, CancellationToken cancellationToken)
    {
        if (await ReadableAsync(tenantId, userId, agentId, id, cancellationToken) is not { } item ||
            (await files.ListTablesAsync(tenantId, item.FileId, cancellationToken)).FirstOrDefault(table => table.Id == tableId) is not { } found)
            return Result<ChatAttachmentLink>.Failure(AgentChatErrors.AttachmentNotFound);
        return Result<ChatAttachmentLink>.Success(ChatAttachmentLinks.Create(storage, found.BlobName!,
            TableFileName(item.FileName, found.Name), "text/csv"));
    }

    // "estimates_2026.xlsx" and sheet "Projects" give "estimates_2026 - Projects.csv"; characters a file name cannot
    // hold become underscores.
    public static string TableFileName(string workbookName, string sheetName)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var name = $"{Path.GetFileNameWithoutExtension(workbookName)} - {sheetName}";
        return new string(name.Select(character => invalid.Contains(character) || char.IsControl(character) ? '_' : character).ToArray()).Trim() + ".csv";
    }

    // An attachment the user owns, uploaded and verified, in a thread the user still has (or not yet in one).
    private async Task<AgentChatAttachmentEntity?> ReadableAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        var item = await attachments.GetForOwnerAsync(id, tenantId, userId, agentId, cancellationToken);
        if (item is null || item.DeletedAt is not null || item.File.ETag is null ||
            item.Status is not (AgentChatAttachmentStatus.Verified or AgentChatAttachmentStatus.Attached))
            return null;
        if (item.SessionId is Guid sessionId &&
            !await sessions.ExistsForUserAsync(sessionId, tenantId, userId, agentId, cancellationToken))
            return null;
        return item;
    }

    public async Task<Result<bool>> DeleteAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid id, CancellationToken cancellationToken)
    {
        var item = await attachments.GetForOwnerAsync(id, tenantId, userId, agentId, cancellationToken);
        if (item is null || item.MessageId is not null)
            return Result<bool>.Failure(AgentChatErrors.AttachmentNotFound);
        await MarkAndCleanAsync([item], cancellationToken);
        return Result<bool>.Success(true);
    }

    public async Task<int> ReleaseForAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        var items = await attachments.ListLiveForAgentAsync(tenantId, agentId, 100, cancellationToken);
        await MarkAndCleanAsync(items, cancellationToken);
        return items.Count;
    }

    public async Task DeleteForSessionsAsync(
        Guid tenantId, Guid userId, Guid agentId, IReadOnlyCollection<Guid> sessionIds, CancellationToken cancellationToken)
    {
        var items = new List<AgentChatAttachmentEntity>();
        foreach (var sessionId in sessionIds)
            items.AddRange(await attachments.ListForSessionAsync(sessionId, tenantId, userId, agentId, cancellationToken));
        await MarkAndCleanAsync(items, cancellationToken);
    }

    public async Task<Result<int>> CleanupAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        var items = await attachments.ListCleanupAsync(tenantId, userId, agentId, DateTime.UtcNow, cancellationToken);
        await MarkAndCleanAsync(items, cancellationToken);
        return Result<int>.Success(items.Count(x => !x.CleanupPending));
    }

    // Marks the attachments deleted, then removes their blob and any copy staged with the provider for
    // file analysis. Once the deletion is committed the cleanup finishes even if the caller goes away;
    // anything that fails stays CleanupPending (with its ProviderFileId) for the cleanup retry.
    private async Task MarkAndCleanAsync(IReadOnlyList<AgentChatAttachmentEntity> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0) return;
        var now = DateTime.UtcNow;
        await SaveAsync(items, item =>
        {
            item.DeletedAt ??= now;
            item.Status = AgentChatAttachmentStatus.Deleted;
            item.CleanupPending = true;
        }, cancellationToken);

        using var timeout = new CancellationTokenSource(CleanupTimeout);
        // Database checks run here, not in the parallel loop: a provider file another live attachment or a knowledge
        // entry of the agent reuses (same bytes) is kept, and a Files blob is released only when no other record uses it.
        var ids = items.Select(item => item.Id).ToArray();
        var shared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var providerFileId in items.Select(item => item.ProviderFileId).OfType<string>().Distinct())
            if ((await fileRepository.GetProviderFileUsersAsync(items[0].TenantId, providerFileId, ids, CancellationToken.None)).Any)
                shared.Add(providerFileId);
        var targets = items.Select(item => (item.Id,
            ProviderFileId: item.ProviderFileId is { } staged && !shared.Contains(staged) ? staged : null)).ToArray();
        var outcomes = new ConcurrentDictionary<Guid, (bool Blob, bool File)>();
        await Parallel.ForEachAsync(targets, new ParallelOptions { MaxDegreeOfParallelism = CleanupConcurrency },
            async (target, _) => outcomes[target.Id] = (true, await DeleteStagedAsync(target, timeout.Token)));
        // The bytes belong to the file, released only when no other record (knowledge, another thread) uses it.
        foreach (var item in items)
            outcomes[item.Id] = (await files.ReleaseAsync(item.TenantId, item.FileId, timeout.Token), outcomes[item.Id].File);

        await SaveAsync(items, item =>
        {
            var outcome = outcomes[item.Id];
            if (outcome.File)
            {
                item.ProviderFileId = null;
                item.ProviderFileStagedAt = null;
            }
            // A blob may still be written until its upload grant expires, so keep retrying until then.
            item.CleanupPending = !outcome.Blob || !outcome.File || item.UploadExpiresAt > DateTime.UtcNow;
            item.CleanupAttempts++;
        }, CancellationToken.None);
    }

    // The background cleanup and a retry from the owner can work on the same rows at once. What a cleanup records is
    // a fact (marked deleted, blob released, provider file gone), so on a row-version conflict it is applied again to
    // the current rows instead of failing the request; after the last attempt the rows stay pending for the worker.
    private async Task SaveAsync(
        IReadOnlyList<AgentChatAttachmentEntity> items, Action<AgentChatAttachmentEntity> apply, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            foreach (var item in items) apply(item);
            if (await attachments.TrySaveChangesAsync(items, cancellationToken)) return;
            if (attempt == CleanupSaveAttempts)
            {
                logger.LogWarning("Chat attachment cleanup was not recorded. ErrorType={ErrorType}, Attempts={Attempts}",
                    "ConcurrencyConflict", attempt);
                return;
            }
        }
    }

    private async Task<bool> DeleteStagedAsync((Guid Id, string? ProviderFileId) target, CancellationToken cancellationToken) =>
        target.ProviderFileId is null || await TryDeleteAsync(target.Id, "StagedProviderFile",
            () => providerResources.DeleteFileAsync(target.ProviderFileId, cancellationToken));

    private async Task<bool> TryDeleteAsync(Guid attachmentId, string resource, Func<Task<bool>> delete)
    {
        string errorType;
        try
        {
            if (await delete()) return true;
            errorType = "ProviderRejected";
        }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            errorType = error.GetType().Name;
        }
        logger.LogWarning("Chat attachment cleanup failed. AttachmentId={AttachmentId}, Resource={Resource}, ErrorType={ErrorType}",
            attachmentId, resource, errorType);
        return false;
    }

    public static ChatAttachmentResponse Response(AgentChatAttachmentEntity item) =>
        new(item.Id, item.FileName, item.ContentType, item.SizeBytes);
}
