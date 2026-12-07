using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

public sealed record KnowledgeSearchHit(string ProviderFileId, string FileName, string Text, double Score);

// Searches one agent's provider vector store. Callers own authorization and tenant scoping.
public interface IKnowledgeSearchService
{
    Task<Result<IReadOnlyList<KnowledgeSearchHit>>> SearchAsync(
        string vectorStoreId, string query, int maxResults, CancellationToken cancellationToken);
}
