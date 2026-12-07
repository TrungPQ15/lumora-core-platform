using Lumora.AI.Platform.Abstractions.Chat;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryChatGeneratedFileSource(IProviderGeneratedFileClient client) : IChatGeneratedFileSource
{
    public async Task<Result<byte[]>> DownloadAsync(
        string containerId, string fileId, long maxBytes, CancellationToken cancellationToken)
    {
        var result = await client.DownloadGeneratedFileAsync(containerId, fileId, maxBytes, cancellationToken);
        return result.IsSuccess
            ? Result<byte[]>.Success(result.Value!)
            : Result<byte[]>.Failure(AgentChatErrors.GeneratedFileUnavailable);
    }

    public async Task<Result<IReadOnlyList<AgentChatGeneratedFile>>> ListWrittenAsync(
        string containerId, int maxFiles, CancellationToken cancellationToken)
    {
        var result = await client.ListGeneratedFilesAsync(containerId, maxFiles, cancellationToken);
        return result.IsSuccess
            ? Result<IReadOnlyList<AgentChatGeneratedFile>>.Success(
                result.Value.Select(file => new AgentChatGeneratedFile(file.ContainerId, file.FileId, file.FileName)).ToArray())
            : Result<IReadOnlyList<AgentChatGeneratedFile>>.Failure(AgentChatErrors.GeneratedFileUnavailable);
    }
}
