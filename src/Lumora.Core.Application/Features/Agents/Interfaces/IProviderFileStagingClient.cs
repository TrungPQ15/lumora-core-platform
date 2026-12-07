using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Agents.Interfaces;

// Uploads a file to the model provider so provider-hosted tools can read it; returns the provider file ID.
public interface IProviderFileStagingClient
{
    Task<Result<string>> UploadAsync(byte[] content, string fileName, CancellationToken cancellationToken);
}
