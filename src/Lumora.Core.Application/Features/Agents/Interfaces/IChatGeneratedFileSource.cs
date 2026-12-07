using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Contracts;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

// Reads a file the provider's code interpreter wrote, while its container lives.
public interface IChatGeneratedFileSource
{
    Task<Result<byte[]>> DownloadAsync(string containerId, string fileId, long maxBytes, CancellationToken cancellationToken);

    // The files code wrote in a container (not the files given to it), oldest first, at most maxFiles.
    Task<Result<IReadOnlyList<AgentChatGeneratedFile>>> ListWrittenAsync(string containerId, int maxFiles, CancellationToken cancellationToken);
}
