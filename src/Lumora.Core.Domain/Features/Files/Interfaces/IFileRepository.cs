using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

// Live records that still use a provider file: chat attachments staged with it, knowledge entries indexed with it.
public sealed record ProviderFileUsers(bool ChatAttachments, bool KnowledgeEntries)
{
    public bool Any => ChatAttachments || KnowledgeEntries;
}

public interface IFileRepository
{
    void Add(FileEntity file);

    // Forgets a file added in this unit of work and not saved yet, for example when its upload failed.
    void Discard(FileEntity file);

    // Tracked, with artifacts.
    Task<FileEntity?> GetAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);

    Task<IReadOnlyList<FileDerivedArtifactEntity>> ListArtifactsAsync(Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);

    // Whether a live record (not deleted) of any purpose still points at the file.
    Task<bool> IsReferencedAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken);

    // A provider file the agent already holds for the same bytes: staged for a live chat attachment or uploaded for a
    // live knowledge entry (both use the same provider upload). Reuse is per agent, so a provider file never outlives
    // the agent that owns it.
    Task<string?> FindProviderFileAsync(
        Guid tenantId, Guid agentId, string contentSha256, string contentType, CancellationToken cancellationToken);

    // Which live records other than the given ones (chat attachment or knowledge entry ids) still use the provider file.
    Task<ProviderFileUsers> GetProviderFileUsersAsync(
        Guid tenantId, string providerFileId, IReadOnlyCollection<Guid> exceptRecordIds, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
