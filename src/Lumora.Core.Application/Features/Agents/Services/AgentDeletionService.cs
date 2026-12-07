using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentDeletionService(
    IAgentRepository agents,
    IAgentProviderResourceCleanupService providerResources,
    Lumora.Core.Application.Features.Files.IFileService files,
    IUnitOfWork unitOfWork,
    ILogger<AgentDeletionService> logger) : IAgentDeletionService
{
    public async Task<Result> DeleteAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        var agent = await agents.GetByIdForTenantAsync(agentId, tenantId, cancellationToken);
        if (agent is null) return Result.Failure(AgentErrors.NotFound);
        if (await agents.HasRetainedHistoryAsync(agentId, tenantId, cancellationToken))
            return Result.Failure(AgentErrors.RetainedHistory);

        // Archive first so chat, uploads and knowledge ingestion stop creating resources during cleanup.
        if (agent.Status != AgentStatus.Archived || agent.IsPublished || !agent.DeletionStartedAt.HasValue)
        {
            agent.Status = AgentStatus.Archived;
            agent.IsPublished = false;
            agent.ArchivedAt ??= DateTime.UtcNow;
            // Partial external cleanup is irreversible; a failed deletion must not be restored as Ready.
            agent.DeletionStartedAt ??= DateTime.UtcNow;
            agent.UpdatedAt = DateTime.UtcNow;
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        // External deletes are idempotent; on any failure keep the rows so a retry can finish cleanup.
        var resources = await agents.GetDeletionResourcesAsync(agentId, tenantId, cancellationToken);
        if (await agents.HasRetainedHistoryAsync(agentId, tenantId, cancellationToken))
            return Result.Failure(AgentErrors.RetainedHistory);
        var failures = 0;
        foreach (var fileId in resources.ProviderFileIds)
            failures += await TryAsync("ProviderFile", () => providerResources.DeleteFileAsync(fileId, cancellationToken));
        foreach (var vectorStoreId in resources.ProviderVectorStoreIds)
            failures += await TryAsync("ProviderVectorStore", () => providerResources.DeleteVectorStoreAsync(vectorStoreId, cancellationToken));
        foreach (var conversationId in resources.ProviderConversationIds)
            failures += await TryAsync("ProviderConversation", () => providerResources.DeleteConversationAsync(conversationId, cancellationToken));
        if (failures > 0)
        {
            logger.LogWarning("Agent deletion stopped after external cleanup failures. AgentId={AgentId}, FailedResources={FailedResources}",
                agentId, failures);
            return Result.Failure(AgentErrors.DeletionCleanupFailed);
        }

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await agents.DeleteWithDependentsAsync(agentId, tenantId, cancellationToken))
            return Result.Failure(AgentErrors.RetainedHistory);
        await transaction.CommitAsync(cancellationToken);
        // The blobs are gone already; this marks the Files records deleted (and removes derived artifacts).
        foreach (var fileId in resources.FileIds)
            await files.ReleaseAsync(tenantId, fileId, CancellationToken.None);
        return Result.Success();

        async Task<int> TryAsync(string resourceType, Func<Task<bool>> delete)
        {
            string? errorType;
            try
            {
                errorType = await delete() ? null : "ProviderDeleteFailed";
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception)
            {
                errorType = exception.GetType().Name;
            }
            if (errorType is null) return 0;
            logger.LogWarning("Agent resource cleanup failed. AgentId={AgentId}, ResourceType={ResourceType}, ErrorType={ErrorType}",
                agentId, resourceType, errorType);
            return 1;
        }
    }
}
