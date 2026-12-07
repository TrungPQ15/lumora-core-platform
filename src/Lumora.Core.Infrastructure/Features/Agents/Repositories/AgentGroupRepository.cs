using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Lumora.Core.Infrastructure.Constants;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class AgentGroupRepository(CoreDbContext context) : IAgentGroupRepository
{
    private const int MaxSequenceRetries = 5;
    private const string ActiveRunIndex = "IX_AgentGroupRuns_SingleActive";

    public async Task AddGroupAsync(AgentGroupEntity group, CancellationToken cancellationToken = default) =>
        await context.AgentGroup.AddAsync(group, cancellationToken);

    public async Task<IReadOnlyList<AgentGroupEntity>> ListForOwnerAsync(
        Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        await WithAgents(context.AgentGroup.AsNoTracking())
            .Where(group => group.TenantId == tenantId && group.OwnerUserId == userId)
            .OrderByDescending(group => group.UpdatedAt)
            .ToListAsync(cancellationToken);

    public Task<AgentGroupEntity?> GetForOwnerAsync(
        Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        WithAgents(context.AgentGroup.AsTracking())
            .FirstOrDefaultAsync(group => group.Id == groupId && group.TenantId == tenantId &&
                group.OwnerUserId == userId, cancellationToken);

    public Task<AgentGroupEntity?> GetForRunAsync(Guid groupId, Guid tenantId, CancellationToken cancellationToken = default) =>
        WithAgents(context.AgentGroup.AsNoTracking())
            .FirstOrDefaultAsync(group => group.Id == groupId && group.TenantId == tenantId, cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, DateTime>> GetLastActivityAsync(
        Guid tenantId, Guid userId, IReadOnlyCollection<Guid> groupIds, CancellationToken cancellationToken = default)
    {
        var rows = await context.AgentGroupConversation.AsNoTracking()
            .Where(conversation => conversation.TenantId == tenantId && conversation.UserId == userId &&
                groupIds.Contains(conversation.GroupId))
            .GroupBy(conversation => conversation.GroupId)
            .Select(group => new { group.Key, Last = group.Max(conversation => conversation.UpdatedAt) })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.Key, row => row.Last);
    }

    public async Task<IReadOnlyList<AgentEntity>> GetAgentsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken = default) =>
        await context.Agent.AsNoTracking()
            .Include(agent => agent.DeploymentModels).ThenInclude(model => model.AiModelDeployment)
            .AsSplitQuery()
            .Where(agent => agent.TenantId == tenantId && agentIds.Contains(agent.Id))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, int>> CountIndexedKnowledgeFilesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> agentIds, CancellationToken cancellationToken = default) =>
        await context.AgentKnowledgeFile.AsNoTracking()
            .Where(file => file.TenantId == tenantId && agentIds.Contains(file.AgentId) &&
                file.Status == KnowledgeFileStatus.Indexed)
            .GroupBy(file => file.AgentId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Key, row => row.Count, cancellationToken);

    public void RemoveMember(AgentGroupMemberEntity member) => context.AgentGroupMember.Remove(member);

    public async Task<IReadOnlyList<AgentGroupConversationEntity>> ListConversationsAsync(
        Guid tenantId, Guid userId, Guid groupId, DateTime? before, Guid? beforeId, int take,
        CancellationToken cancellationToken = default)
    {
        var query = context.AgentGroupConversation.AsNoTracking()
            .Where(conversation => conversation.TenantId == tenantId && conversation.UserId == userId &&
                conversation.GroupId == groupId);
        if (before.HasValue && beforeId.HasValue)
            query = query.Where(conversation => conversation.UpdatedAt < before.Value ||
                conversation.UpdatedAt == before.Value && conversation.Id.CompareTo(beforeId.Value) < 0);
        return await query.OrderByDescending(conversation => conversation.UpdatedAt)
            .ThenByDescending(conversation => conversation.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<AgentGroupConversationEntity>> ListConversationsForGroupAsync(
        Guid tenantId, Guid groupId, CancellationToken cancellationToken = default) =>
        await context.AgentGroupConversation.AsTracking()
            .Where(conversation => conversation.TenantId == tenantId && conversation.GroupId == groupId)
            .ToListAsync(cancellationToken);

    public Task<AgentGroupConversationEntity?> GetConversationAsync(
        Guid conversationId, Guid groupId, Guid tenantId, Guid userId, CancellationToken cancellationToken = default) =>
        context.AgentGroupConversation.AsTracking()
            .FirstOrDefaultAsync(conversation => conversation.Id == conversationId && conversation.GroupId == groupId &&
                conversation.TenantId == tenantId && conversation.UserId == userId, cancellationToken);

    public Task<AgentGroupConversationEntity?> GetConversationForRunAsync(
        Guid conversationId, Guid tenantId, CancellationToken cancellationToken = default) =>
        context.AgentGroupConversation.IgnoreQueryFilters().AsTracking()
            .FirstOrDefaultAsync(conversation => conversation.Id == conversationId && conversation.TenantId == tenantId,
                cancellationToken);

    public async Task AddConversationAsync(AgentGroupConversationEntity conversation, CancellationToken cancellationToken = default) =>
        await context.AgentGroupConversation.AddAsync(conversation, cancellationToken);

    public async Task<IReadOnlyList<AgentGroupMessageEntity>> ListMessagesBeforeAsync(
        Guid tenantId, Guid conversationId, long? beforeSequence, int take, CancellationToken cancellationToken = default) =>
        await WithAttachments(context.AgentGroupMessage.AsNoTracking())
            .Where(message => message.TenantId == tenantId && message.ConversationId == conversationId &&
                (!beforeSequence.HasValue || message.Sequence < beforeSequence.Value))
            .OrderByDescending(message => message.Sequence)
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgentGroupMessageEntity>> ListMessagesAfterAsync(
        Guid tenantId, Guid conversationId, long afterSequence, int take, CancellationToken cancellationToken = default) =>
        await WithAttachments(context.AgentGroupMessage.AsNoTracking())
            .Where(message => message.TenantId == tenantId && message.ConversationId == conversationId &&
                message.Sequence > afterSequence)
            .OrderBy(message => message.Sequence)
            .Take(take)
            .ToListAsync(cancellationToken);

    public Task<AgentGroupMessageEntity?> GetMessageByClientRequestIdAsync(
        Guid tenantId, Guid clientRequestId, CancellationToken cancellationToken = default) =>
        WithAttachments(context.AgentGroupMessage.IgnoreQueryFilters().AsNoTracking())
            .FirstOrDefaultAsync(message => message.TenantId == tenantId && message.ClientRequestId == clientRequestId,
                cancellationToken);

    public Task<bool> HasUserMessageAfterAsync(
        Guid tenantId, Guid conversationId, long sequence, CancellationToken cancellationToken = default) =>
        context.AgentGroupMessage.AnyAsync(message => message.TenantId == tenantId &&
            message.ConversationId == conversationId && message.Sender == AgentGroupMessageSender.User &&
            message.Sequence > sequence, cancellationToken);

    public async Task AddMessageAsync(AgentGroupMessageEntity message, CancellationToken cancellationToken = default) =>
        await context.AgentGroupMessage.AddAsync(message, cancellationToken);

    public Task<AgentGroupRunEntity?> GetActiveRunAsync(
        Guid tenantId, Guid conversationId, CancellationToken cancellationToken = default) =>
        context.AgentGroupRun.AsTracking()
            .FirstOrDefaultAsync(run => run.TenantId == tenantId && run.ConversationId == conversationId &&
                (run.Status == AgentGroupRunStatus.Queued || run.Status == AgentGroupRunStatus.Running), cancellationToken);

    public Task<AgentGroupRunEntity?> GetLatestRunAsync(
        Guid tenantId, Guid conversationId, CancellationToken cancellationToken = default) =>
        context.AgentGroupRun.AsTracking()
            .Where(run => run.TenantId == tenantId && run.ConversationId == conversationId)
            .OrderByDescending(run => run.CreatedAt).ThenByDescending(run => run.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<AgentGroupRunEntity?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        context.AgentGroupRun.AsTracking().FirstOrDefaultAsync(run => run.Id == runId, cancellationToken);

    public async Task<IReadOnlyList<AgentGroupRunEntity>> ListActiveRunsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default) =>
        await context.AgentGroupRun.AsTracking()
            .Where(run => run.TenantId == tenantId && conversationIds.Contains(run.ConversationId) &&
                (run.Status == AgentGroupRunStatus.Queued || run.Status == AgentGroupRunStatus.Running))
            .ToListAsync(cancellationToken);

    public async Task AddRunAsync(AgentGroupRunEntity run, CancellationToken cancellationToken = default) =>
        await context.AgentGroupRun.AddAsync(run, cancellationToken);

    public Task<AgentGroupParticipantEntity?> GetParticipantAsync(
        Guid tenantId, Guid conversationId, Guid agentId, CancellationToken cancellationToken = default) =>
        context.AgentGroupParticipant.AsTracking()
            .FirstOrDefaultAsync(participant => participant.TenantId == tenantId &&
                participant.ConversationId == conversationId && participant.AgentId == agentId, cancellationToken);

    public async Task<IReadOnlyList<string>> ListProviderConversationIdsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default) =>
        await context.AgentGroupParticipant.AsNoTracking()
            .Where(participant => participant.TenantId == tenantId && conversationIds.Contains(participant.ConversationId) &&
                participant.ProviderConversationId != null && participant.ProviderConversationId != "")
            .Select(participant => participant.ProviderConversationId!)
            .Distinct()
            .ToListAsync(cancellationToken);

    public async Task AddParticipantAsync(AgentGroupParticipantEntity participant, CancellationToken cancellationToken = default) =>
        await context.AgentGroupParticipant.AddAsync(participant, cancellationToken);

    public async Task AddUsageAsync(AiUsageRecordEntity usage, CancellationToken cancellationToken = default) =>
        await context.AiUsageRecord.AddAsync(usage, cancellationToken);

    public async Task<AgentGroupSaveOutcome> SaveAsync(
        AgentGroupConversationEntity? conversation,
        IReadOnlyList<AgentGroupMessageEntity> appended,
        CancellationToken cancellationToken = default)
    {
        var baseSequence = conversation?.LastSequence ?? 0;
        var baseCount = conversation?.MessageCount ?? 0;
        var outcome = AgentGroupSaveOutcome.Saved;
        foreach (var entry in context.ChangeTracker.Entries<AgentGroupRunEntity>()
                     .Where(entry => entry.State == EntityState.Modified))
        {
            // Heartbeats write live progress outside this context, so a saved run must always replace it.
            entry.Property(run => run.ActiveAgentId).IsModified = true;
            entry.Property(run => run.PartialContent).IsModified = true;
        }
        for (var attempt = 1; ; attempt++)
        {
            if (conversation is not null)
            {
                for (var index = 0; index < appended.Count; index++)
                {
                    appended[index].ConversationId = conversation.Id;
                    appended[index].Sequence = baseSequence + index + 1;
                }
                conversation.LastSequence = baseSequence + appended.Count;
                conversation.MessageCount = baseCount + appended.Count;
            }
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return outcome;
            }
            catch (DbUpdateConcurrencyException) when (conversation is not null && attempt < MaxSequenceRetries)
            {
                var entry = context.Entry(conversation);
                var current = await entry.GetDatabaseValuesAsync(cancellationToken);
                if (current is null) throw;
                entry.OriginalValues.SetValues(current);
                baseSequence = current.GetValue<long>(nameof(AgentGroupConversationEntity.LastSequence));
                baseCount = current.GetValue<int>(nameof(AgentGroupConversationEntity.MessageCount));
                var title = current.GetValue<string>(nameof(AgentGroupConversationEntity.Title));
                if (title.Length > 0) conversation.Title = title;
                conversation.Status = current.GetValue<AgentChatSessionStatus>(nameof(AgentGroupConversationEntity.Status));
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception, out var constraint))
            {
                if (constraint == ActiveRunIndex)
                {
                    var added = context.ChangeTracker.Entries<AgentGroupRunEntity>()
                        .Where(entry => entry.State == EntityState.Added).ToArray();
                    if (added.Length == 0) { DiscardChanges(); return AgentGroupSaveOutcome.ActiveRunExists; }
                    foreach (var entry in added) entry.State = EntityState.Detached;
                    outcome = AgentGroupSaveOutcome.ActiveRunExists;
                    continue;
                }
                if (constraint?.Contains(nameof(AgentGroupMessageEntity.ClientRequestId), StringComparison.Ordinal) == true)
                {
                    DiscardChanges();
                    return AgentGroupSaveOutcome.DuplicateClientRequest;
                }
                throw;
            }
        }
    }

    public void DiscardChanges() => context.ChangeTracker.Clear();

    private static bool IsUniqueViolation(DbUpdateException exception, out string? constraint)
    {
        constraint = (exception.InnerException as PostgresException) is { SqlState: PostgresErrorCodes.UniqueViolation } postgres
            ? postgres.ConstraintName
            : null;
        return constraint is not null;
    }

    // Explicit filter: replay lookups ignore query filters but must still hide deleted files.
    private static IQueryable<AgentGroupMessageEntity> WithAttachments(IQueryable<AgentGroupMessageEntity> query) =>
        query.Include(message => message.Attachments.Where(attachment => attachment.DeletedAt == null)).ThenInclude(attachment => attachment.File);

    private static IQueryable<AgentGroupEntity> WithAgents(IQueryable<AgentGroupEntity> query) =>
        query.Include(group => group.Members.OrderBy(member => member.SortOrder))
            .ThenInclude(member => member.Agent)
            .ThenInclude(agent => agent.DeploymentModels)
            .ThenInclude(model => model.AiModelDeployment)
            // The functions a member selected decide whether its group replies use the run loop (Phase 7 P6.3).
            .Include(group => group.Members)
            .ThenInclude(member => member.Agent)
            .ThenInclude(agent => agent.OntologyFunctions)
            .Include(group => group.Members)
            .ThenInclude(member => member.Agent)
            .ThenInclude(agent => agent.Ontologies)
            .AsSplitQuery();
}

public sealed class AgentGroupRunLeaseStore(CoreDbContext context) : IAgentGroupRunLeaseStore
{
    public async Task<Guid?> TryClaimAsync(string owner, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var candidates = await context.AgentGroupRun.AsNoTracking()
            .Where(run => run.Status == AgentGroupRunStatus.Queued ||
                run.Status == AgentGroupRunStatus.Running && run.LeaseExpiresAt < now)
            .OrderBy(run => run.UpdatedAt)
            .Select(run => new { run.Id, run.Status })
            .Take(5)
            .ToListAsync(cancellationToken);
        foreach (var candidate in candidates)
        {
            var claimed = await context.AgentGroupRun
                .Where(run => run.Id == candidate.Id && run.Status == candidate.Status &&
                    (run.Status == AgentGroupRunStatus.Queued || run.LeaseExpiresAt < now))
                .ExecuteUpdateAsync(update => update
                    .SetProperty(run => run.Status, AgentGroupRunStatus.Running)
                    .SetProperty(run => run.LeaseOwner, owner)
                    .SetProperty(run => run.LeaseExpiresAt, now + lease)
                    .SetProperty(run => run.UpdatedAt, now), cancellationToken);
            if (claimed == 1) return candidate.Id;
        }
        return null;
    }

    public async Task<AgentGroupLeaseState> RenewAsync(
        Guid runId, string owner, TimeSpan lease, Guid? activeAgentId, string? partialContent,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var renewed = await context.AgentGroupRun
            .Where(run => run.Id == runId && run.LeaseOwner == owner && run.Status == AgentGroupRunStatus.Running)
            .ExecuteUpdateAsync(update => update
                .SetProperty(run => run.LeaseExpiresAt, now + lease)
                .SetProperty(run => run.ActiveAgentId, activeAgentId)
                .SetProperty(run => run.PartialContent, partialContent)
                .SetProperty(run => run.UpdatedAt, now), cancellationToken);
        if (renewed != 1) return new(false, false);
        var stop = await context.AgentGroupRun.AsNoTracking()
            .Where(run => run.Id == runId).Select(run => run.StopRequested).FirstOrDefaultAsync(cancellationToken);
        return new(true, stop);
    }

    public async Task ReleaseAsync(Guid runId, string owner, CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await context.AgentGroupRun
            .Where(run => run.Id == runId && run.LeaseOwner == owner && run.Status == AgentGroupRunStatus.Running)
            .ExecuteUpdateAsync(update => update
                .SetProperty(run => run.LeaseExpiresAt, now)
                .SetProperty(run => run.ActiveAgentId, (Guid?)null)
                .SetProperty(run => run.PartialContent, (string?)null)
                .SetProperty(run => run.UpdatedAt, now), cancellationToken);
    }
}
