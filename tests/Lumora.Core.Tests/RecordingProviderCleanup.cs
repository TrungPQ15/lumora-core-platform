using System.Collections.Concurrent;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Tests;

// Records provider deletions. Cleanup runs a few deletions in parallel, so the records are thread-safe.
internal sealed class RecordingProviderCleanup : IAgentProviderResourceCleanupService
{
    private readonly ConcurrentQueue<string> _conversations = new();
    private readonly ConcurrentQueue<string> _files = new();

    public IReadOnlyList<string> DeletedConversations => _conversations.ToArray();
    public IReadOnlyList<string> DeletedFiles => _files.ToArray();
    // File IDs whose deletion the provider rejects, as during an outage.
    public ConcurrentDictionary<string, bool> FailingFiles { get; } = new();
    // Runs before each deletion, for example to cancel the caller's request mid-cleanup.
    public Action? BeforeDelete { get; set; }

    // Conversation IDs whose deletion the provider rejects.
    public ConcurrentDictionary<string, bool> FailingConversations { get; } = new();

    public Task<bool> DeleteConversationAsync(string providerConversationId, CancellationToken cancellationToken)
    {
        BeforeDelete?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        if (FailingConversations.ContainsKey(providerConversationId)) return Task.FromResult(false);
        _conversations.Enqueue(providerConversationId);
        return Task.FromResult(true);
    }

    public Task<bool> DeleteFileAsync(string providerFileId, CancellationToken cancellationToken)
    {
        BeforeDelete?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        if (FailingFiles.ContainsKey(providerFileId)) return Task.FromResult(false);
        _files.Enqueue(providerFileId);
        return Task.FromResult(true);
    }

    public Task<bool> DeleteVectorStoreAsync(string vectorStoreId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    private readonly ConcurrentQueue<(string VectorStore, string File)> _knowledge = new();
    public IReadOnlyList<(string VectorStore, string File)> RemovedKnowledgeFiles => _knowledge.ToArray();

    public Task<bool> RemoveKnowledgeFileAsync(string vectorStoreId, string providerFileId, bool deleteFile, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (FailingFiles.ContainsKey(providerFileId)) return Task.FromResult(false);
        _knowledge.Enqueue((vectorStoreId, providerFileId));
        if (deleteFile) _files.Enqueue(providerFileId);
        return Task.FromResult(true);
    }
}
