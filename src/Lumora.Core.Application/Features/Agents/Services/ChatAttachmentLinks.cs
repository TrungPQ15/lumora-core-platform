using Lumora.Core.Application.Features.Agents.Contracts;
using Lumora.Core.Application.Features.Agents.Interfaces;

namespace Lumora.Core.Application.Features.Agents.Services;

/// <summary>Read-only links to private chat files that expire after <see cref="ChatAttachmentRules.ReadLinkLifetime"/>.</summary>
public static class ChatAttachmentLinks
{
    public static ChatAttachmentLink Create(IChatAttachmentStorage storage, string blobName, string fileName, string contentType,
        DateTimeOffset? now = null)
    {
        var expiresAt = (now ?? DateTimeOffset.UtcNow).Add(ChatAttachmentRules.ReadLinkLifetime);
        return new(storage.CreateReadUrl(blobName, fileName, contentType, expiresAt), fileName, contentType, expiresAt);
    }
}
