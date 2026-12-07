using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Runtime;

public interface IChatGeneratedFileService
{
    // Copies the files the reply's code wrote from the provider into Files and attaches them to the assistant message
    // (added to the unit of work; the caller saves with the message). The files the answer cites are delivered; when it
    // cites none, the files the code wrote in the reply's containers are, so a missing link never loses a file. Any file
    // type is delivered (GeneratedFileTypes); a file that is too large or cannot be read is skipped and logged, never
    // failing the reply.
    Task<IReadOnlyList<AgentChatAttachmentEntity>> DeliverAsync(
        AgentChatSessionEntity session, AgentChatMessageEntity message,
        IReadOnlyList<AgentChatGeneratedFile>? files, IReadOnlyList<string>? codeContainers,
        CancellationToken cancellationToken);
}

public sealed class ChatGeneratedFileService(
    IChatGeneratedFileSource source,
    IFileService fileService,
    ILogger<ChatGeneratedFileService> logger) : IChatGeneratedFileService
{
    public const int MaxFilesPerReply = 5;

    public async Task<IReadOnlyList<AgentChatAttachmentEntity>> DeliverAsync(
        AgentChatSessionEntity session, AgentChatMessageEntity message,
        IReadOnlyList<AgentChatGeneratedFile>? files, IReadOnlyList<string>? codeContainers,
        CancellationToken cancellationToken)
    {
        var candidates = files is { Count: > 0 } ? files : await WrittenAsync(session, codeContainers, cancellationToken);
        var delivered = new List<AgentChatAttachmentEntity>();
        foreach (var file in candidates.Take(MaxFilesPerReply))
        {
            var name = GeneratedFileTypes.SafeName(file.FileName);
            if (name is null)
            {
                logger.LogInformation("Generated file skipped: it has no usable name. SessionId={SessionId}, FileId={FileId}",
                    session.Id, file.FileId);
                continue;
            }
            var download = await source.DownloadAsync(file.ContainerId, file.FileId, GeneratedFileTypes.MaxBytes, cancellationToken);
            if (!download.IsSuccess || download.Value!.Length == 0)
            {
                logger.LogWarning("Generated file not delivered. SessionId={SessionId}, FileId={FileId}, Reason={Reason}",
                    session.Id, file.FileId, download.IsSuccess ? "Empty" : download.Error!.Code);
                continue;
            }

            var contentType = GeneratedFileTypes.ContentTypeFor(name, download.Value!);
            FileEntity stored;
            try
            {
                stored = await fileService.StoreAsync(session.TenantId, session.UserId, FilePurpose.ChatAttachment,
                    name, contentType, download.Value!, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Storage down (2026-11-22: Azurite was not running) must not discard a finished answer.
                logger.LogWarning("Generated file not stored. SessionId={SessionId}, FileId={FileId}, ErrorType={ErrorType}",
                    session.Id, file.FileId, exception.GetType().Name);
                continue;
            }
            var now = DateTime.UtcNow;
            var attachment = new AgentChatAttachmentEntity
            {
                TenantId = session.TenantId,
                UserId = session.UserId,
                AgentId = session.AgentId,
                SessionId = session.Id,
                MessageId = message.Id,
                FileName = name,
                ContentType = contentType,
                SizeBytes = stored.SizeBytes,
                FileId = stored.Id,
                File = stored,
                Status = AgentChatAttachmentStatus.Attached,
                CreatedAt = now,
                UploadExpiresAt = now,
                VerifiedAt = now
            };
            message.Attachments.Add(attachment);
            delivered.Add(attachment);
        }
        return delivered;
    }

    // The files code wrote in the reply's containers, for an answer that cites none of them.
    private async Task<IReadOnlyList<AgentChatGeneratedFile>> WrittenAsync(
        AgentChatSessionEntity session, IReadOnlyList<string>? codeContainers, CancellationToken cancellationToken)
    {
        var written = new List<AgentChatGeneratedFile>();
        foreach (var container in codeContainers ?? [])
        {
            if (written.Count >= MaxFilesPerReply) break;
            var listed = await source.ListWrittenAsync(container, MaxFilesPerReply - written.Count, cancellationToken);
            if (listed.IsSuccess) written.AddRange(listed.Value!);
            else
                logger.LogWarning("Generated files could not be listed. SessionId={SessionId}, Reason={Reason}",
                    session.Id, listed.Error!.Code);
        }
        return written;
    }
}
