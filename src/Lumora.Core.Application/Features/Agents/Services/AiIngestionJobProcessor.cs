using Lumora.Core.Application.Common.Constants;
using Lumora.Core.Application.Features.Agents.Messages;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AiIngestionJobProcessor(
    IIngestionJobRepository ingestionJobRepository,
    IAgentKnowledgeFileRepository knowledgeFileRepository,
    IAgentProviderBindingRepository providerBindingRepository,
    IPrivateBlobStorageService blobStorageService,
    IFileRepository fileRepository,
    IAgentKnowledgeIndexingService knowledgeIndexingService,
    IUnitOfWork unitOfWork,
    ILogger<AiIngestionJobProcessor> logger,
    // Images in knowledge are read by the agent's model (2026-12-16); the usage recorder exists only in the API host.
    Lumora.AI.Platform.Abstractions.Chat.IAgentChatRuntime? chatRuntime = null,
    Lumora.Core.Application.Features.Agents.Usage.IAiFeatureUsageRecorder? usageRecorder = null)
    : IAiIngestionJobProcessor
{
    public async Task ProcessAsync(
        AiAgentFileIngestMessage message,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var startedAt = Stopwatch.GetTimestamp();

        IngestionJobEntity? job = null;
        AgentKnowledgeFileEntity? knowledgeFile = null;

        try
        {
            ValidateJobLookupIdentifiers(message);

            job = await ingestionJobRepository.GetByIdForTenantAsync(
                message.JobId,
                message.TenantId,
                cancellationToken);
            if (job is null)
            {
                throw new InvalidOperationException("Ingestion job was not found for the specified tenant.");
            }

            ValidateAgentAndFileIdentifiers(message);
            knowledgeFile = await knowledgeFileRepository.GetByIdForTenantAndAgentAsync(
                message.KnowledgeFileId,
                message.TenantId,
                message.AgentId,
                cancellationToken);
            if (knowledgeFile is null)
            {
                throw new InvalidOperationException(
                    "Agent knowledge file was not found for the specified tenant and agent.");
            }

            ValidateBlobReferences(message);
            ValidateOwnershipConsistency(message, job, knowledgeFile);

            if (job.Status == IngestionJobStatus.Succeeded &&
                knowledgeFile.Status == KnowledgeFileStatus.Indexed)
            {
                logger.LogDebug(
                    "Ignoring duplicate completed ingestion message. JobId={JobId}, TenantId={TenantId}, AgentId={AgentId}, KnowledgeFileId={KnowledgeFileId}",
                    job.Id,
                    job.TenantId,
                    job.AgentId,
                    knowledgeFile.Id);
                return;
            }

            if (knowledgeFile.Status == KnowledgeFileStatus.Deleted)
            {
                // Deleted while queued: never index it.
                logger.LogInformation(
                    "Ignoring ingestion message for a deleted knowledge file. JobId={JobId}, TenantId={TenantId}, AgentId={AgentId}, KnowledgeFileId={KnowledgeFileId}",
                    job.Id,
                    job.TenantId,
                    job.AgentId,
                    knowledgeFile.Id);
                return;
            }

            var binding = await providerBindingRepository.GetActiveByAgentForTenantAsync(
                message.AgentId,
                message.TenantId,
                AgentProviderNames.MicrosoftFoundry,
                cancellationToken);
            if (binding is null || string.IsNullOrWhiteSpace(binding.ProviderVectorStoreId))
            {
                throw new InvalidOperationException(
                    "The agent does not have a ready Microsoft Foundry vector store.");
            }

            if (binding.RuntimeType != AgentRuntimeType.Prompt ||
                binding.InteractionMode != AgentInteractionMode.Text)
            {
                throw new InvalidOperationException(
                    "Knowledge indexing is supported only for text prompt agents.");
            }

            await MarkRunningAsync(job, knowledgeFile, cancellationToken);

            if (string.IsNullOrWhiteSpace(knowledgeFile.ProviderFileId))
            {
                // The file is the only record of where the bytes are.
                var file = await fileRepository.GetAsync(knowledgeFile.TenantId, knowledgeFile.FileId, cancellationToken)
                    ?? throw new InvalidOperationException("The knowledge file's stored file was not found.");
                // Spreadsheets and images are indexed as a text made from them, never as the provider file a chat
                // attachment with the same bytes may already have.
                var converted = KnowledgeFileContentTypes.IsTable(knowledgeFile.ContentType) ||
                    KnowledgeFileContentTypes.IsImage(knowledgeFile.ContentType);
                // The agent may already hold the same bytes (a staged chat attachment, another knowledge entry):
                // index that provider file instead of uploading a second copy.
                var providerFileId = !converted && file.ContentSha256 is { } hash
                    ? await fileRepository.FindProviderFileAsync(knowledgeFile.TenantId, knowledgeFile.AgentId, hash, file.ContentType, cancellationToken)
                    : null;
                if (providerFileId is null)
                {
                    // The provider upload needs a seekable stream (multipart length and retries), so the blob's
                    // streaming download is buffered; knowledge files are already bounded by the upload request size.
                    await using var source = await BufferAsync(knowledgeFile, file, cancellationToken);
                    var content = await KnowledgeFileContent.PrepareAsync(source.ToArray(), knowledgeFile.FileName,
                        knowledgeFile.ContentType, ImageReading(binding, knowledgeFile), cancellationToken);
                    await using var upload = new MemoryStream(content.Bytes, writable: false);
                    providerFileId = await knowledgeIndexingService.UploadFileAsync(upload, content.FileName, cancellationToken);
                }
                knowledgeFile.ProviderFileId = providerFileId;
                knowledgeFileRepository.Update(knowledgeFile);
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }

            await knowledgeIndexingService.IndexFileAsync(
                binding.ProviderVectorStoreId,
                knowledgeFile.ProviderFileId,
                cancellationToken);
            await MarkSucceededAsync(
                job,
                knowledgeFile,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                cancellationToken);
        }
        catch (Exception exception)
        {
            await RecordFailureAsync(job, knowledgeFile, exception);
            logger.LogError(
                exception,
                "Operation {Operation} failed in {Component}. TraceId={TraceId}, JobId={JobId}, TenantId={TenantId}, AgentId={AgentId}, KnowledgeFileId={KnowledgeFileId}, ErrorType={ErrorType}, ErrorMessage={ErrorMessage}",
                "ProcessIngestionJob",
                nameof(AiIngestionJobProcessor),
                Activity.Current?.TraceId.ToString(),
                message.JobId,
                message.TenantId,
                message.AgentId,
                message.KnowledgeFileId,
                exception.GetType().Name,
                "Agent file ingestion failed.");
            throw;
        }
    }

    private KnowledgeFileContent.ImageReading ImageReading(AgentProviderBindingEntity binding, AgentKnowledgeFileEntity knowledgeFile) =>
        new(chatRuntime, binding.ModelDeploymentName, usageRecorder,
            knowledgeFile.UploadedByUserId is { } userId
                ? new Lumora.Core.Application.Features.Agents.Usage.AiFeatureUsageSource(knowledgeFile.TenantId, userId,
                    knowledgeFile.AgentId, KnowledgeFileContent.ImageUsageFeature, knowledgeFile.Id)
                : null);

    private async Task<MemoryStream> BufferAsync(AgentKnowledgeFileEntity knowledgeFile, FileEntity file, CancellationToken cancellationToken)
    {
        await using var download = await blobStorageService.DownloadAsync(file.BlobContainer, file.BlobName, cancellationToken);
        var buffer = new MemoryStream(knowledgeFile.SizeInBytes is > 0 and <= int.MaxValue ? (int)knowledgeFile.SizeInBytes : 0);
        await download.CopyToAsync(buffer, cancellationToken);
        buffer.Position = 0;
        return buffer;
    }

    private static void ValidateJobLookupIdentifiers(AiAgentFileIngestMessage message)
    {
        if (message.JobId == Guid.Empty || message.TenantId == Guid.Empty)
        {
            throw new InvalidOperationException("Job and tenant identifiers are required.");
        }
    }

    private static void ValidateAgentAndFileIdentifiers(AiAgentFileIngestMessage message)
    {
        if (message.AgentId == Guid.Empty || message.KnowledgeFileId == Guid.Empty)
        {
            throw new InvalidOperationException("Agent and knowledge-file identifiers are required.");
        }
    }

    private static void ValidateBlobReferences(AiAgentFileIngestMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.BlobContainer) ||
            string.IsNullOrWhiteSpace(message.BlobName))
        {
            throw new InvalidOperationException("Blob container and blob name are required.");
        }
    }

    private static void ValidateOwnershipConsistency(
        AiAgentFileIngestMessage message,
        IngestionJobEntity job,
        AgentKnowledgeFileEntity knowledgeFile)
    {
        if (message.TenantId != job.TenantId ||
            message.AgentId != job.AgentId ||
            message.KnowledgeFileId != job.KnowledgeFileId ||
            knowledgeFile.TenantId != message.TenantId ||
            knowledgeFile.AgentId != message.AgentId)
        {
            throw new InvalidOperationException(
                "Ingestion message ownership does not match the stored job and knowledge file.");
        }
    }

    private async Task MarkRunningAsync(
        IngestionJobEntity job,
        AgentKnowledgeFileEntity knowledgeFile,
        CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        job.Status = IngestionJobStatus.Running;
        job.StartedAt ??= startedAt;
        job.AttemptCount++;
        job.ErrorMessage = null;
        job.CompletedAt = null;
        knowledgeFile.Status = KnowledgeFileStatus.Ingesting;
        knowledgeFile.ErrorMessage = null;

        ingestionJobRepository.Update(job);
        knowledgeFileRepository.Update(knowledgeFile);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Operation {Operation} status changed in {Component}. TraceId={TraceId}, JobId={JobId}, TenantId={TenantId}, AgentId={AgentId}, KnowledgeFileId={KnowledgeFileId}, FileName={FileName}, ContentType={ContentType}, SizeInBytes={SizeInBytes}, AttemptCount={AttemptCount}, Status={Status}",
            "ProcessIngestionJob",
            nameof(AiIngestionJobProcessor),
            Activity.Current?.TraceId.ToString(),
            job.Id,
            job.TenantId,
            job.AgentId,
            knowledgeFile.Id,
            knowledgeFile.FileName,
            knowledgeFile.ContentType,
            knowledgeFile.SizeInBytes,
            job.AttemptCount,
            job.Status);
    }

    private async Task MarkSucceededAsync(
        IngestionJobEntity job,
        AgentKnowledgeFileEntity knowledgeFile,
        double durationMs,
        CancellationToken cancellationToken)
    {
        var completedAt = DateTime.UtcNow;
        knowledgeFile.Status = KnowledgeFileStatus.Indexed;
        knowledgeFile.IndexedAt = completedAt;
        knowledgeFile.ErrorMessage = null;
        job.Status = IngestionJobStatus.Succeeded;
        job.CompletedAt = completedAt;
        job.ErrorMessage = null;

        knowledgeFileRepository.Update(knowledgeFile);
        ingestionJobRepository.Update(job);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Operation {Operation} status changed in {Component}. TraceId={TraceId}, JobId={JobId}, TenantId={TenantId}, AgentId={AgentId}, KnowledgeFileId={KnowledgeFileId}, FileName={FileName}, ContentType={ContentType}, SizeInBytes={SizeInBytes}, DurationMs={DurationMs}, Status={Status}",
            "ProcessIngestionJob",
            nameof(AiIngestionJobProcessor),
            Activity.Current?.TraceId.ToString(),
            job.Id,
            job.TenantId,
            job.AgentId,
            knowledgeFile.Id,
            knowledgeFile.FileName,
            knowledgeFile.ContentType,
            knowledgeFile.SizeInBytes,
            durationMs,
            job.Status);
    }

    private async Task RecordFailureAsync(
        IngestionJobEntity? job,
        AgentKnowledgeFileEntity? knowledgeFile,
        Exception exception)
    {
        if (job is null && knowledgeFile is null)
        {
            return;
        }

        var failedAt = DateTime.UtcNow;
        var errorSummary = $"Ingestion failed ({exception.GetType().Name}).";

        try
        {
            if (job is not null)
            {
                job.Status = IngestionJobStatus.Failed;
                job.ErrorMessage = errorSummary;
                job.CompletedAt = failedAt;
                ingestionJobRepository.Update(job);
            }

            if (knowledgeFile is not null)
            {
                knowledgeFile.Status = KnowledgeFileStatus.Failed;
                knowledgeFile.ErrorMessage = errorSummary;
                knowledgeFileRepository.Update(knowledgeFile);
            }

            await unitOfWork.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception statusUpdateException)
        {
            logger.LogError(
                statusUpdateException,
                "Operation {Operation} failed in {Component}. TraceId={TraceId}, JobId={JobId}, KnowledgeFileId={KnowledgeFileId}, ErrorType={ErrorType}, ErrorMessage={ErrorMessage}",
                "PersistIngestionFailureStatus",
                nameof(AiIngestionJobProcessor),
                Activity.Current?.TraceId.ToString(),
                job?.Id,
                knowledgeFile?.Id,
                statusUpdateException.GetType().Name,
                "Failed to persist the ingestion failure status.");
        }
    }

}