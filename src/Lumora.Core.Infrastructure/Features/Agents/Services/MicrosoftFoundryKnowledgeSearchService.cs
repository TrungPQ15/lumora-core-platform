using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryKnowledgeSearchService(IFoundryFileSearchClient fileSearchClient)
    : IKnowledgeSearchService
{
    public async Task<Result<IReadOnlyList<KnowledgeSearchHit>>> SearchAsync(
        string vectorStoreId, string query, int maxResults, CancellationToken cancellationToken)
    {
        var result = await fileSearchClient.SearchAsync(
            new FoundryFileSearchRequest(vectorStoreId, query, maxResults), cancellationToken);
        if (!result.IsSuccess || result.Value is null)
            return Result<IReadOnlyList<KnowledgeSearchHit>>.Failure(AgentChatErrors.KnowledgeSearchUnavailable);
        return Result<IReadOnlyList<KnowledgeSearchHit>>.Success(result.Value
            .Select(hit => new KnowledgeSearchHit(hit.ProviderFileId, hit.FileName, hit.Text, hit.Score))
            .ToArray());
    }
}
