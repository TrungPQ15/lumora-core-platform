using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentRetentionRepository(CoreDbContext db) : IAgentRetentionRepository
{
    public async Task<IReadOnlyList<(Guid TenantId, Guid AgentId)>> ListArchivedWithFilesAsync(DateTime now, int limit,
        CancellationToken cancellationToken) =>
        (await (from agent in db.Agent.AsNoTracking()
                join settings in db.AgentRetentionSettings.AsNoTracking() on agent.TenantId equals settings.TenantId
                where settings.ArchivedAgentFileDays > 0 && agent.Status == AgentStatus.Archived && agent.ArchivedAt != null &&
                    agent.ArchivedAt.Value.AddDays(settings.ArchivedAgentFileDays) < now &&
                    (db.AgentChatAttachment.IgnoreQueryFilters().Any(item => item.AgentId == agent.Id && item.Status != AgentChatAttachmentStatus.Deleted) ||
                     db.AgentKnowledgeFile.Any(item => item.AgentId == agent.Id && item.Status != KnowledgeFileStatus.Deleted))
                orderby agent.ArchivedAt
                select new { agent.TenantId, agent.Id })
            .Take(limit).ToListAsync(cancellationToken))
        .Select(item => (item.TenantId, item.Id)).ToArray();

    public async Task<IReadOnlyList<Guid>> ListLiveKnowledgeFileIdsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        await db.AgentKnowledgeFile.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.AgentId == agentId && item.Status != KnowledgeFileStatus.Deleted &&
                item.Status != KnowledgeFileStatus.Ingesting)
            .Select(item => item.Id).ToListAsync(cancellationToken);

    public Task<AgentRetentionSettingsEntity?> GetSettingsAsync(Guid tenantId, bool tracking, CancellationToken cancellationToken) =>
        (tracking ? db.AgentRetentionSettings.AsTracking() : db.AgentRetentionSettings.AsNoTracking())
            .SingleOrDefaultAsync(settings => settings.TenantId == tenantId, cancellationToken);

    public void AddSettings(AgentRetentionSettingsEntity settings) => db.AgentRetentionSettings.Add(settings);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);
}
