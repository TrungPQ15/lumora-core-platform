using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

public sealed class AgentKnowledgeFileDeletionService(
    ITenantUserRepository tenantUsers,
    IAgentKnowledgeFileRepository knowledgeFiles,
    IAgentProviderBindingRepository bindings,
    IAgentProviderResourceCleanupService providerCleanup,
    IFileService files,
    IFileRepository fileRecords,
    IUnitOfWork unitOfWork) : IAgentKnowledgeFileDeletionService
{
    public async Task<Result> DeleteAsync(DeleteAgentKnowledgeFileCommand command, CancellationToken cancellationToken)
    {
        if (!await tenantUsers.IsActiveMemberAsync(command.TenantId, command.UserId, cancellationToken))
            return Result.Failure(AgentKnowledgeFileErrors.TenantMembershipRequired);
        return await RemoveAsync(command, cancellationToken);
    }

    public Task<Result> DeleteForRetentionAsync(Guid tenantId, Guid agentId, Guid knowledgeFileId, CancellationToken cancellationToken) =>
        RemoveAsync(new DeleteAgentKnowledgeFileCommand(tenantId, Guid.Empty, agentId, knowledgeFileId), cancellationToken);

    private async Task<Result> RemoveAsync(DeleteAgentKnowledgeFileCommand command, CancellationToken cancellationToken)
    {
        var knowledge = await knowledgeFiles.GetByIdForTenantAndAgentAsync(
            command.KnowledgeFileId, command.TenantId, command.AgentId, cancellationToken);
        if (knowledge is null || knowledge.Status == KnowledgeFileStatus.Deleted)
            return Result.Failure(AgentKnowledgeFileErrors.KnowledgeFileNotFound);
        // A running ingestion would add the file to the vector store after this removal.
        if (knowledge.Status == KnowledgeFileStatus.Ingesting)
            return Result.Failure(AgentKnowledgeFileErrors.IndexingInProgress);

        // Provider first: if it fails nothing changes, so the user can retry and no indexed file is orphaned.
        if (!string.IsNullOrWhiteSpace(knowledge.ProviderFileId))
        {
            // The agent reuses one provider file for the same bytes: another knowledge entry keeps it in the vector
            // store, a chat attachment keeps the file itself.
            var users = await fileRecords.GetProviderFileUsersAsync(
                command.TenantId, knowledge.ProviderFileId, [knowledge.Id], cancellationToken);
            if (!users.KnowledgeEntries &&
                !await RemoveFromProviderAsync(command, knowledge.ProviderFileId, deleteFile: !users.ChatAttachments, cancellationToken))
                return Result.Failure(AgentKnowledgeFileErrors.ProviderCleanupFailed);
        }

        knowledge.Status = KnowledgeFileStatus.Deleted;
        knowledge.ErrorMessage = null;
        knowledgeFiles.Update(knowledge);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // Bytes last, and never failing the request: a file still used elsewhere (the chat attachment it was
        // promoted from) is kept.
        await files.ReleaseAsync(command.TenantId, knowledge.FileId, CancellationToken.None);
        return Result.Success();
    }

    private async Task<bool> RemoveFromProviderAsync(
        DeleteAgentKnowledgeFileCommand command, string providerFileId, bool deleteFile, CancellationToken cancellationToken)
    {
        var binding = await bindings.GetActiveByAgentForTenantAsync(
            command.AgentId, command.TenantId, AgentProviderNames.MicrosoftFoundry, cancellationToken);
        if (!string.IsNullOrWhiteSpace(binding?.ProviderVectorStoreId))
            return await providerCleanup.RemoveKnowledgeFileAsync(binding.ProviderVectorStoreId, providerFileId, deleteFile, cancellationToken);
        return !deleteFile || await providerCleanup.DeleteFileAsync(providerFileId, cancellationToken);
    }
}
