using Microsoft.EntityFrameworkCore;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Persistence;
using Npgsql;

namespace Lumora.Core.Infrastructure.Repositories;

public class AgentRepository : BaseRepository<AgentEntity>, IAgentRepository
{
    public AgentRepository(CoreDbContext context) : base(context)
    {
    }

    public async Task<AgentEntity?> GetByIdForTenantAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        return await _context.Agent
            .AsTracking()
            .Include(agent => agent.Category)
            .Include(agent => agent.DeploymentModels)
            .ThenInclude(model => model.AiModelDeployment)
            .Include(agent => agent.OntologyFunctions)
            .Include(agent => agent.Ontologies)
            .ThenInclude(item => item.Pack)
            .Include(agent => agent.Ontologies)
            .ThenInclude(item => item.Version)
            .Include(agent => agent.ProviderBindings)
            .AsSplitQuery()
            .FirstOrDefaultAsync(
                agent => agent.Id == id && agent.TenantId == tenantId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<AgentEntity>> ListByTenantAsync(
        Guid tenantId,
        string? searchTerm,
        CancellationToken cancellationToken = default)
    {
        var query = _context.Agent
            .AsNoTracking()
            .Include(agent => agent.Category)
            .Include(agent => agent.DeploymentModels)
            .ThenInclude(model => model.AiModelDeployment)
            // The chat shows the memory button for agents that use memory (Phase 18).
            .Include(agent => agent.OntologyFunctions)
            .AsSplitQuery()
            .Where(agent => agent.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            query = query.Where(agent => agent.Name.Contains(searchTerm));
        }

        return await query
            .OrderBy(agent => agent.Name)
            .ToListAsync(cancellationToken);
    }

    public Task<bool> ExistsByNameForTenantAsync(
        Guid tenantId,
        string name,
        Guid? exceptAgentId,
        CancellationToken cancellationToken = default)
    {
        return _context.Agent.AnyAsync(
            agent => agent.TenantId == tenantId &&
                agent.Name == name &&
                (!exceptAgentId.HasValue || agent.Id != exceptAgentId.Value),
            cancellationToken);
    }

    public Task<int> CountUsingPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        _context.Agent.IgnoreQueryFilters().CountAsync(agent => agent.TenantId == tenantId &&
            agent.Ontologies.Any(item => item.PackId == packId), cancellationToken);

    public async Task<bool> HasRetainedHistoryAsync(Guid id, Guid tenantId, CancellationToken cancellationToken)
        => await _context.AgentChatSession.IgnoreQueryFilters()
               .AnyAsync(x => x.AgentId == id && x.TenantId == tenantId, cancellationToken) ||
           await _context.AgentChatAttachment.IgnoreQueryFilters()
               .AnyAsync(x => x.AgentId == id && x.TenantId == tenantId, cancellationToken) ||
           await _context.AiUsageRecord.AnyAsync(x => x.AgentId == id && x.TenantId == tenantId, cancellationToken) ||
           await _context.AgentGroupMember.AnyAsync(x => x.AgentId == id && x.TenantId == tenantId, cancellationToken) ||
           await _context.AgentGroup.IgnoreQueryFilters()
               .AnyAsync(x => x.CoordinatorAgentId == id && x.TenantId == tenantId, cancellationToken) ||
           await _context.AgentGroupMessage.IgnoreQueryFilters()
               .AnyAsync(x => x.AgentId == id && x.TenantId == tenantId, cancellationToken);

    public async Task<AgentDeletionResources> GetDeletionResourcesAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        var conversations = await _context.AgentChatSession.IgnoreQueryFilters().AsNoTracking()
            .Where(session => session.TenantId == tenantId && session.AgentId == id && session.ProviderConversationId != "")
            .Select(session => session.ProviderConversationId).Distinct().ToArrayAsync(cancellationToken);
        var chatAttachments = await _context.AgentChatAttachment.IgnoreQueryFilters().AsNoTracking()
            .Where(attachment => attachment.TenantId == tenantId && attachment.AgentId == id)
            .Select(attachment => new { attachment.ProviderFileId, attachment.FileId }).ToArrayAsync(cancellationToken);
        var files = await _context.AgentKnowledgeFile.AsNoTracking()
            .Where(file => file.TenantId == tenantId && file.AgentId == id)
            .Select(file => new { file.ProviderFileId, file.FileId })
            .ToArrayAsync(cancellationToken);
        var vectorStores = await _context.AgentProviderBinding.AsNoTracking()
            .Where(binding => binding.TenantId == tenantId && binding.AgentId == id && binding.ProviderVectorStoreId != null)
            .Select(binding => binding.ProviderVectorStoreId!).Distinct().ToArrayAsync(cancellationToken);
        return new(
            conversations,
            // Knowledge files and chat attachments staged for file analysis both live with the provider.
            files.Select(file => file.ProviderFileId).Concat(chatAttachments.Select(attachment => attachment.ProviderFileId))
                .Where(fileId => !string.IsNullOrWhiteSpace(fileId)).Select(fileId => fileId!).Distinct().ToArray(),
            vectorStores.Where(storeId => !string.IsNullOrWhiteSpace(storeId)).ToArray(),
            chatAttachments.Select(attachment => attachment.FileId).Concat(files.Select(file => file.FileId)).Distinct().ToArray());
    }

    public async Task<bool> DeleteWithDependentsAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        if (await HasRetainedHistoryAsync(id, tenantId, cancellationToken)) return false;
        // History FKs remain Restrict, protecting concurrent inserts as well as existing records.
        await _context.IngestionJob.Where(job => job.TenantId == tenantId && job.AgentId == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.AgentKnowledgeFile.Where(file => file.TenantId == tenantId && file.AgentId == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.AgentProviderBinding.Where(binding => binding.TenantId == tenantId && binding.AgentId == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.AgentDeploymentModel.Where(model => model.TenantId == tenantId && model.AgentId == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.AgentOntologyFunction.Where(function => function.TenantId == tenantId && function.AgentId == id)
            .ExecuteDeleteAsync(cancellationToken);
        await _context.AgentOntologyPack.Where(item => item.TenantId == tenantId && item.AgentId == id)
            .ExecuteDeleteAsync(cancellationToken);
        try
        {
            return await _context.Agent.Where(agent => agent.TenantId == tenantId && agent.Id == id &&
                    agent.Status == Lumora.Core.Domain.Enums.AgentStatus.Archived)
                .ExecuteDeleteAsync(cancellationToken) == 1;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return false;
        }
    }
}