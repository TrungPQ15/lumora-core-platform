using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Ontology.Functions;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Runtime;

public sealed record ChatFileStagingRequest(
    Guid TenantId,
    Guid UserId,
    Guid AgentId,
    Guid? SessionId,
    IReadOnlyList<PreparedChatAttachment> Current);

public interface IChatFileStagingService
{
    // The thread's newest attachments (this message first), staged with the provider. Files that cannot be
    // read or uploaded are skipped and logged; the provider file ID is cached on the tracked attachment and
    // saved with the caller's next save.
    Task<IReadOnlyList<OntologyStagedFile>> StageAsync(ChatFileStagingRequest request, CancellationToken cancellationToken);
}

public sealed class ChatFileStagingService(
    IAgentChatAttachmentRepository attachments,
    IChatAttachmentStorage storage,
    IProviderFileStagingClient provider,
    IFileRepository files,
    ILogger<ChatFileStagingService> logger) : IChatFileStagingService
{
    public const int MaxStagedFiles = 10;

    public async Task<IReadOnlyList<OntologyStagedFile>> StageAsync(
        ChatFileStagingRequest request, CancellationToken cancellationToken)
    {
        var current = request.Current.ToDictionary(item => item.Attachment.Id);
        var earlier = request.SessionId is Guid sessionId
            ? (await attachments.ListForSessionAsync(sessionId, request.TenantId, request.UserId, request.AgentId, cancellationToken))
                .Where(item => item.DeletedAt == null && item.Status == AgentChatAttachmentStatus.Attached && item.File.ETag != null)
                .OrderByDescending(item => item.CreatedAt)
            : Enumerable.Empty<AgentChatAttachmentEntity>();
        var candidates = request.Current.Select(item => item.Attachment)
            .Concat(earlier.Where(item => !current.ContainsKey(item.Id)))
            .Take(MaxStagedFiles)
            .ToArray();

        var staged = new List<OntologyStagedFile>(candidates.Length);
        foreach (var attachment in candidates)
        {
            if (attachment.ProviderFileId is null && await ReusableAsync(attachment, cancellationToken) is { } reused)
            {
                // The agent already holds the same bytes (another thread, or its knowledge): no second upload.
                attachment.ProviderFileId = reused;
                attachment.ProviderFileStagedAt = DateTime.UtcNow;
            }
            if (attachment.ProviderFileId is null)
            {
                var uploaded = await UploadAsync(attachment, current.GetValueOrDefault(attachment.Id), cancellationToken);
                if (uploaded is null) continue;
                attachment.ProviderFileId = uploaded;
                attachment.ProviderFileStagedAt = DateTime.UtcNow;
            }
            staged.Add(new(attachment.Id, attachment.FileName, attachment.ContentType, attachment.ProviderFileId));
        }
        return staged;
    }

    private async Task<string?> ReusableAsync(AgentChatAttachmentEntity attachment, CancellationToken cancellationToken)
    {
        var file = attachment.File;
        return file.ContentSha256 is { } hash
            ? await files.FindProviderFileAsync(attachment.TenantId, attachment.AgentId, hash, file.ContentType, cancellationToken)
            : null;
    }

    private async Task<string?> UploadAsync(
        AgentChatAttachmentEntity attachment, PreparedChatAttachment? prepared, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = prepared?.Content.Bytes ??
                await storage.ReadAsync(attachment.File.BlobName, attachment.File.ETag!, attachment.SizeBytes, cancellationToken);
            var result = await provider.UploadAsync(bytes, attachment.FileName, cancellationToken);
            if (result.IsSuccess) return result.Value;
            logger.LogWarning("Chat file staging failed. AttachmentId={AttachmentId}, ErrorType={ErrorType}",
                attachment.Id, result.Error!.Code);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Chat file staging failed. AttachmentId={AttachmentId}, ErrorType={ErrorType}",
                attachment.Id, exception.GetType().Name);
        }
        return null;
    }
}
