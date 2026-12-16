using Lumora.AI.Platform.Ingestion;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Agents.Messages;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Application.Features.Tenants.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using FluentValidation;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentKnowledgeFileCommandService(
    IAgentRepository agentRepository,
    IAgentProviderBindingCommandService providerBindingCommandService,
    ITenantUserRepository tenantUserRepository,
    IAgentKnowledgeFileRepository knowledgeFileRepository,
    IIngestionJobRepository ingestionJobRepository,
    IQueueMessagePublisher queueMessagePublisher,
    IUnitOfWork unitOfWork,
    IValidator<UploadAgentKnowledgeFileCommand> validator,
    IFileService files,
    IAgentChatAttachmentRepository chatAttachments) : IAgentKnowledgeFileCommandService
{
    // The file holding a knowledge entry's bytes; OwnsFile is false when a chat attachment uses the same file.
    private sealed record StoredBlob(FileEntity File, bool OwnsFile);

    public async Task<Result<AgentKnowledgeFileUploadResponse>> UploadAsync(
        UploadAgentKnowledgeFileCommand command,
        CancellationToken cancellationToken)
    {
        command = command with
        {
            ContentType = ContentTypeFor(command.FileName, command.ContentType)
        };

        var validation = await validator.ValidateAsync(command, cancellationToken);
        if (!validation.IsValid)
        {
            return Result<AgentKnowledgeFileUploadResponse>.Failure(AgentValidation.Error(validation));
        }

        var agent = await ReadyAgentAsync(command.TenantId, command.UploadedByUserId, command.AgentId, cancellationToken);
        if (!agent.IsSuccess) return Result<AgentKnowledgeFileUploadResponse>.Failure(agent.Error!);

        var knowledgeFileId = Guid.CreateVersion7();
        var fileName = SafeFileNameSanitizer.Sanitize(command.FileName);
        // One Files record at the tenant path, with a server-computed hash.
        var bytes = await ReadBoundedAsync(command.Content!, command.SizeInBytes, cancellationToken);
        // The server decides the type: the name must end in that type's extension and the bytes must be that type
        // (2026-12-06, the browser's declared Content-Type alone was trusted before).
        if (bytes is null || !MatchesContent(fileName, command.ContentType, bytes))
            return Result<AgentKnowledgeFileUploadResponse>.Failure(AgentKnowledgeFileErrors.InvalidUpload);
        var file = await files.StoreAsync(command.TenantId, command.UploadedByUserId, FilePurpose.Knowledge,
            fileName, command.ContentType, bytes, cancellationToken);
        var stored = new StoredBlob(file, OwnsFile: true);
        return await QueueAsync(knowledgeFileId, command.TenantId, command.AgentId, command.UploadedByUserId, fileName,
            command.ContentType, stored, cancellationToken);
    }

    public async Task<Result<AgentKnowledgeFileUploadResponse>> PromoteChatAttachmentAsync(
        PromoteChatAttachmentCommand command,
        CancellationToken cancellationToken)
    {
        var attachment = await chatAttachments.GetForOwnerAsync(
            command.AttachmentId, command.TenantId, command.UserId, command.AgentId, cancellationToken);
        if (attachment is null || attachment.DeletedAt is not null || attachment.File.ETag is null ||
            attachment.Status is not (AgentChatAttachmentStatus.Verified or AgentChatAttachmentStatus.Attached))
            return Result<AgentKnowledgeFileUploadResponse>.Failure(AgentChatErrors.AttachmentNotFound);
        var contentType = NormalizeContentType(attachment.ContentType);
        if (!KnowledgeFileContentTypes.Allowed.Contains(contentType))
            return Result<AgentKnowledgeFileUploadResponse>.Failure(AgentKnowledgeFileErrors.UnsupportedKnowledgeType);
        var agent = await ReadyAgentAsync(command.TenantId, command.UserId, command.AgentId, cancellationToken);
        if (!agent.IsSuccess) return Result<AgentKnowledgeFileUploadResponse>.Failure(agent.Error!);

        var file = attachment.File;
        if (await knowledgeFileRepository.ExistsForFileAsync(command.TenantId, command.AgentId, file.Id, cancellationToken))
            return Result<AgentKnowledgeFileUploadResponse>.Failure(AgentKnowledgeFileErrors.AlreadyInKnowledge);
        if (file.Status != FileStatus.Available)
            return Result<AgentKnowledgeFileUploadResponse>.Failure(AgentChatErrors.AttachmentNotFound);

        var stored = new StoredBlob(file, OwnsFile: false);
        return await QueueAsync(Guid.CreateVersion7(), command.TenantId, command.AgentId, command.UserId,
            SafeFileNameSanitizer.Sanitize(attachment.FileName), contentType, stored, cancellationToken);
    }

    // Checks shared by upload and promotion: an active tenant member and an agent whose knowledge store is ready.
    private async Task<Result<AgentEntity>> ReadyAgentAsync(Guid tenantId, Guid userId, Guid agentId, CancellationToken cancellationToken)
    {
        if (!await tenantUserRepository.IsActiveMemberAsync(tenantId, userId, cancellationToken))
            return Result<AgentEntity>.Failure(AgentKnowledgeFileErrors.TenantMembershipRequired);
        var agent = await agentRepository.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null) return Result<AgentEntity>.Failure(AgentKnowledgeFileErrors.AgentNotFound);
        if (agent.Status == AgentStatus.Archived) return Result<AgentEntity>.Failure(AgentKnowledgeFileErrors.AgentNotReady);
        var knowledgeSetup = await providerBindingCommandService.ProvisionAsync(
            new ProvisionAgentCommand(agent.Id, agent.TenantId, EnableFileSearch: true), cancellationToken);
        return knowledgeSetup.IsSuccess ? Result<AgentEntity>.Success(agent) : Result<AgentEntity>.Failure(knowledgeSetup.Error!);
    }

    private async Task<Result<AgentKnowledgeFileUploadResponse>> QueueAsync(
        Guid knowledgeFileId, Guid tenantId, Guid agentId, Guid userId, string fileName, string contentType, StoredBlob stored,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var knowledgeFile = new AgentKnowledgeFileEntity
        {
            Id = knowledgeFileId,
            TenantId = tenantId,
            AgentId = agentId,
            UploadedByUserId = userId,
            FileId = stored.File.Id,
            FileName = fileName,
            ContentType = contentType,
            SizeInBytes = stored.File.SizeBytes,
            FileVersion = 1,
            Status = KnowledgeFileStatus.QueuedForIngestion,
            UploadedAt = now
        };

        var job = new IngestionJobEntity
        {
            TenantId = tenantId,
            AgentId = agentId,
            KnowledgeFileId = knowledgeFile.Id,
            JobType = IngestionJobType.AgentKnowledgeFileIngest,
            Status = IngestionJobStatus.Queued,
            AttemptCount = 0,
            CreatedAt = now
        };

        try
        {
            await knowledgeFileRepository.AddAsync(knowledgeFile, cancellationToken);
            await ingestionJobRepository.AddAsync(job, cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // A new knowledge upload's file is released (its bytes deleted); a shared chat file stays.
            if (stored.OwnsFile) await files.ReleaseAsync(tenantId, stored.File.Id, CancellationToken.None);

            throw;
        }

        try
        {
            var message = new AiAgentFileIngestMessage
            {
                JobId = job.Id,
                TenantId = tenantId,
                AgentId = agentId,
                KnowledgeFileId = knowledgeFile.Id,
                BlobContainer = stored.File.BlobContainer,
                BlobName = stored.File.BlobName,
                FileName = knowledgeFile.FileName,
                ContentType = knowledgeFile.ContentType,
                SizeInBytes = knowledgeFile.SizeInBytes,
                ChecksumSha256 = stored.File.ContentSha256,
                FileVersion = knowledgeFile.FileVersion,
                RequestedByUserId = userId,
                RequestedAt = now
            };

            await queueMessagePublisher.PublishAsync(
                ServiceBusQueueNames.AiAgentFileIngest,
                message,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await MarkQueueFailureAsync(job, knowledgeFile);
            throw;
        }
        catch (Exception)
        {
            await MarkQueueFailureAsync(job, knowledgeFile);
            return Result<AgentKnowledgeFileUploadResponse>.Failure(
                AgentKnowledgeFileErrors.QueuePublishFailed);
        }

        return Result<AgentKnowledgeFileUploadResponse>.Success(
            new AgentKnowledgeFileUploadResponse(
                agentId,
                knowledgeFile.Id,
                job.Id,
                knowledgeFile.FileName,
                knowledgeFile.Status));
    }

    // The upload body, or null when it is not exactly the declared size.
    private static async Task<byte[]?> ReadBoundedAsync(Stream content, long declaredSize, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > declaredSize) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.Length == declaredSize ? buffer.ToArray() : null;
    }

    private static readonly Dictionary<string, string> KnowledgeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [KnowledgeFileContentTypes.Pdf] = ".pdf",
        [KnowledgeFileContentTypes.PlainText] = ".txt",
        [KnowledgeFileContentTypes.Markdown] = ".md",
        [KnowledgeFileContentTypes.WordDocument] = ".docx"
    };

    /// <summary>The extension belongs to the declared type and the bytes really are that type.</summary>
    public static bool MatchesContent(string fileName, string contentType, byte[] bytes) =>
        KnowledgeExtensions.TryGetValue(contentType, out var extension) &&
        string.Equals(Path.GetExtension(fileName), extension, StringComparison.OrdinalIgnoreCase) &&
        ChatAttachmentRules.ValidContent(bytes, contentType.ToLowerInvariant());

    /// <summary>
    /// The type the file name's extension stands for, else the browser's declared type. Production 2026-12-16:
    /// Safari on iPhone sends a .md file without text/markdown (an empty or generic type), so a Markdown upload was
    /// refused as an unsupported type. The bytes are still checked against the type in <see cref="MatchesContent"/>.
    /// </summary>
    public static string ContentTypeFor(string? fileName, string? declaredContentType)
    {
        var extension = Path.GetExtension(fileName ?? "");
        foreach (var (contentType, typeExtension) in KnowledgeExtensions)
            if (string.Equals(typeExtension, extension, StringComparison.OrdinalIgnoreCase)) return contentType;
        return NormalizeContentType(declaredContentType ?? "");
    }

    private static string NormalizeContentType(string contentType) =>
        contentType.Split(';', 2)[0].Trim();

    private async Task MarkQueueFailureAsync(
        IngestionJobEntity job,
        AgentKnowledgeFileEntity knowledgeFile)
    {
        job.Status = IngestionJobStatus.Failed;
        job.ErrorMessage = AgentKnowledgeFileErrors.QueuePublishFailed.Code;
        job.CompletedAt = DateTime.UtcNow;
        knowledgeFile.Status = KnowledgeFileStatus.Failed;
        knowledgeFile.ErrorMessage = AgentKnowledgeFileErrors.QueuePublishFailed.Code;
        ingestionJobRepository.Update(job);
        knowledgeFileRepository.Update(knowledgeFile);
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
    }
}
