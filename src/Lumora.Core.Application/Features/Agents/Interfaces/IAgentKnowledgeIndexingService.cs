namespace Lumora.Core.Application.Features.Agents.Interfaces;

public interface IAgentKnowledgeIndexingService
{
    Task<string> UploadFileAsync(
        Stream content,
        string fileName,
        CancellationToken cancellationToken);

    Task IndexFileAsync(
        string vectorStoreId,
        string providerFileId,
        CancellationToken cancellationToken);
}