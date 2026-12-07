namespace Lumora.Core.Application.Features.Agents.Interfaces;

// Idempotent provider cleanup: resources that no longer exist count as deleted.
public interface IAgentProviderResourceCleanupService
{
    Task<bool> DeleteConversationAsync(string providerConversationId, CancellationToken cancellationToken);
    Task<bool> DeleteFileAsync(string providerFileId, CancellationToken cancellationToken);
    Task<bool> DeleteVectorStoreAsync(string vectorStoreId, CancellationToken cancellationToken);

    // Removes the file from the vector store, then deletes it unless another record still uses it. Idempotent.
    Task<bool> RemoveKnowledgeFileAsync(string vectorStoreId, string providerFileId, bool deleteFile, CancellationToken cancellationToken);
}
