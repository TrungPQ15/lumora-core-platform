using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentKnowledgeFileRepository(CoreDbContext context)
    : BaseRepository<AgentKnowledgeFileEntity>(context), IAgentKnowledgeFileRepository
{
    public Task<AgentKnowledgeFileEntity?> GetByIdForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return _context.AgentKnowledgeFile
            .AsNoTracking()
            .FirstOrDefaultAsync(
                file => file.Id == id && file.TenantId == tenantId,
                cancellationToken);
    }

    public Task<AgentKnowledgeFileEntity?> GetByIdForTenantAndAgentAsync(
        Guid id,
        Guid tenantId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        return _context.AgentKnowledgeFile
            .AsNoTracking()
            .FirstOrDefaultAsync(
                file => file.Id == id && file.TenantId == tenantId && file.AgentId == agentId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<AgentKnowledgeFileEntity>> ListByTenantAndAgentAsync(
        Guid tenantId,
        Guid agentId,
        CancellationToken cancellationToken = default)
    {
        return await _context.AgentKnowledgeFile
            .AsNoTracking()
            .Where(file => file.TenantId == tenantId && file.AgentId == agentId)
            .OrderByDescending(file => file.UploadedAt)
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AgentKnowledgeFileEntity>> ListByProviderFileIdsAsync(
        Guid tenantId,
        Guid agentId,
        IReadOnlyCollection<string> providerFileIds,
        CancellationToken cancellationToken = default)
    {
        if (providerFileIds.Count == 0) return [];
        return await _context.AgentKnowledgeFile
            .AsNoTracking()
            // Entries of the agent share a provider file when their bytes match, so a deleted entry can still be in
            // the vector store through a live one; only live entries are named.
            .Where(file => file.TenantId == tenantId && file.AgentId == agentId && file.Status != KnowledgeFileStatus.Deleted &&
                file.ProviderFileId != null && providerFileIds.Contains(file.ProviderFileId))
            .ToArrayAsync(cancellationToken);
    }

    public Task<bool> ExistsForFileAsync(Guid tenantId, Guid agentId, Guid fileId, CancellationToken cancellationToken) =>
        _context.AgentKnowledgeFile.AnyAsync(item => item.TenantId == tenantId && item.AgentId == agentId && item.FileId == fileId &&
            item.Status != KnowledgeFileStatus.Deleted, cancellationToken);
}
