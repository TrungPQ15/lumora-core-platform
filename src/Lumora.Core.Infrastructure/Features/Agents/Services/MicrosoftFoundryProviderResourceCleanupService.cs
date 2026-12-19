using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryProviderResourceCleanupService(
    IAgentChatRuntime runtime,
    IFoundryFileSearchClient fileSearchClient) : IAgentProviderResourceCleanupService
{
    // A conversation held only by voice has nothing stored at the provider.
    public async Task<bool> DeleteConversationAsync(string providerConversationId, CancellationToken cancellationToken) =>
        Lumora.Core.Application.Features.Agents.Services.AgentVoiceConversations.IsVoiceOnly(providerConversationId) ||
        (await runtime.DeleteConversationAsync(providerConversationId, cancellationToken)).IsSuccess;

    public async Task<bool> DeleteFileAsync(string providerFileId, CancellationToken cancellationToken) =>
        (await fileSearchClient.DeleteFileAsync(providerFileId, cancellationToken)).IsSuccess;

    public async Task<bool> DeleteVectorStoreAsync(string vectorStoreId, CancellationToken cancellationToken) =>
        (await fileSearchClient.DeleteVectorStoreAsync(vectorStoreId, cancellationToken)).IsSuccess;

    public async Task<bool> RemoveKnowledgeFileAsync(
        string vectorStoreId, string providerFileId, bool deleteFile, CancellationToken cancellationToken) =>
        (await fileSearchClient.RemoveFileFromVectorStoreAsync(vectorStoreId, providerFileId, cancellationToken)).IsSuccess &&
        (!deleteFile || (await fileSearchClient.DeleteFileAsync(providerFileId, cancellationToken)).IsSuccess);
}
