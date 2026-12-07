namespace Lumora.Core.Application.Features.Agents.Contracts;

public sealed record BlobUploadResult(
    string BlobContainer,
    string BlobName,
    long SizeInBytes,
    // The stored blob's ETag, so later reads can require these exact bytes.
    string? ETag = null);