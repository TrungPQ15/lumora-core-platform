using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Infrastructure.Features.Agents.Options;
using Microsoft.Extensions.Options;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryKnowledgeIndexingService(
    IFoundryFileSearchClient fileSearchClient,
    IOptions<FoundryFileSearchOptions> fileSearchOptions)
    : IAgentKnowledgeIndexingService
{
    public async Task<string> UploadFileAsync(
        Stream content,
        string fileName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var result = await fileSearchClient.UploadFileAsync(content, fileName, cancellationToken);
        if (!result.IsSuccess)
            throw new InvalidOperationException(result.Error);

        return result.Value;
    }

    public async Task IndexFileAsync(
        string vectorStoreId,
        string providerFileId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(vectorStoreId);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerFileId);

        var result = await fileSearchClient.IndexFileAsync(new FoundryFileIndexRequest(
            vectorStoreId,
            providerFileId,
            TimeSpan.FromSeconds(fileSearchOptions.Value.PollTimeoutSeconds),
            TimeSpan.FromSeconds(fileSearchOptions.Value.PollIntervalSeconds)), cancellationToken);
        if (!result.IsSuccess)
            throw new InvalidOperationException(result.Error);
    }
}