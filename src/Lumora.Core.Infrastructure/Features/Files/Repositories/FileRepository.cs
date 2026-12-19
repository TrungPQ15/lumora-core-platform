using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class FileRepository(CoreDbContext context) : IFileRepository
{
    public void Add(FileEntity file) => context.File.Add(file);

    public void Discard(FileEntity file) => context.Entry(file).State = EntityState.Detached;

    public Task<FileEntity?> GetAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
        context.File.AsTracking().Include(file => file.Artifacts)
            .FirstOrDefaultAsync(file => file.TenantId == tenantId && file.Id == fileId, cancellationToken);

    public async Task<IReadOnlyList<FileDerivedArtifactEntity>> ListArtifactsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
    {
        if (fileIds.Count == 0) return [];
        var ids = fileIds.ToArray();
        return await context.FileDerivedArtifact.AsNoTracking()
            .Where(artifact => artifact.TenantId == tenantId && ids.Contains(artifact.FileId))
            .OrderBy(artifact => artifact.Name).ToListAsync(cancellationToken);
    }

    public async Task<bool> IsReferencedAsync(Guid tenantId, Guid fileId, CancellationToken cancellationToken) =>
        await context.AgentChatAttachment.IgnoreQueryFilters()
            .AnyAsync(item => item.TenantId == tenantId && item.FileId == fileId && item.DeletedAt == null, cancellationToken) ||
        await context.AgentGroupAttachment.IgnoreQueryFilters()
            .AnyAsync(item => item.TenantId == tenantId && item.FileId == fileId && item.DeletedAt == null, cancellationToken) ||
        await context.AgentKnowledgeFile.IgnoreQueryFilters()
            .AnyAsync(item => item.TenantId == tenantId && item.FileId == fileId && item.Status != KnowledgeFileStatus.Deleted, cancellationToken) ||
        await context.OntologySourceFile
            .AnyAsync(item => item.TenantId == tenantId && item.FileId == fileId, cancellationToken) ||
        await context.OntologyPack
            .AnyAsync(item => item.TenantId == tenantId && (item.ModelFileId == fileId || item.MappingFileId == fileId), cancellationToken) ||
        await context.Set<ChannelAttachmentEntity>()
            .AnyAsync(item => item.TenantId == tenantId && item.FileId == fileId, cancellationToken);

    public async Task<string?> FindProviderFileAsync(
        Guid tenantId, Guid agentId, string contentSha256, string contentType, CancellationToken cancellationToken) =>
        await (from attachment in context.AgentChatAttachment.AsNoTracking()
               join file in context.File.AsNoTracking() on new { attachment.TenantId, Id = attachment.FileId }
                   equals new { file.TenantId, file.Id }
               where attachment.TenantId == tenantId && attachment.AgentId == agentId && attachment.DeletedAt == null &&
                     attachment.ProviderFileId != null && file.ContentSha256 == contentSha256 && file.ContentType == contentType
               orderby attachment.ProviderFileStagedAt descending
               select attachment.ProviderFileId).FirstOrDefaultAsync(cancellationToken) ??
        await (from knowledge in context.AgentKnowledgeFile.AsNoTracking()
               join file in context.File.AsNoTracking() on new { knowledge.TenantId, Id = knowledge.FileId }
                   equals new { file.TenantId, file.Id }
               where knowledge.TenantId == tenantId && knowledge.AgentId == agentId &&
                     knowledge.Status != KnowledgeFileStatus.Deleted && knowledge.ProviderFileId != null &&
                     file.ContentSha256 == contentSha256 && file.ContentType == contentType
               orderby knowledge.UploadedAt descending
               select knowledge.ProviderFileId).FirstOrDefaultAsync(cancellationToken);

    public async Task<ProviderFileUsers> GetProviderFileUsersAsync(
        Guid tenantId, string providerFileId, IReadOnlyCollection<Guid> exceptRecordIds, CancellationToken cancellationToken)
    {
        var except = exceptRecordIds.ToArray();
        var chat = await context.AgentChatAttachment.IgnoreQueryFilters().AnyAsync(item => item.TenantId == tenantId &&
            item.ProviderFileId == providerFileId && item.DeletedAt == null && !except.Contains(item.Id), cancellationToken);
        var knowledge = await context.AgentKnowledgeFile.IgnoreQueryFilters().AnyAsync(item => item.TenantId == tenantId &&
            item.ProviderFileId == providerFileId && item.Status != KnowledgeFileStatus.Deleted && !except.Contains(item.Id), cancellationToken);
        return new(chat, knowledge);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
