using Lumora.AI.Platform.Abstractions.Providers;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Errors;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Infrastructure.Features.Agents.Services;

public sealed class MicrosoftFoundryProviderFileStagingClient(IFoundryFileSearchClient files) : IProviderFileStagingClient
{
    public async Task<Result<string>> UploadAsync(byte[] content, string fileName, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(content, writable: false);
        var result = await files.UploadFileAsync(stream, fileName, cancellationToken);
        return result.IsSuccess && !string.IsNullOrWhiteSpace(result.Value)
            ? Result<string>.Success(result.Value)
            : Result<string>.Failure(AgentChatErrors.FileStagingUnavailable);
    }
}
