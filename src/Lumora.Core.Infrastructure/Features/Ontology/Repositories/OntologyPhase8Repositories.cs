using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class OntologyAutomationRepository(CoreDbContext context) : IOntologyAutomationRepository
{
    public void Add(OntologyAutomationRunEntity run) => context.OntologyAutomationRun.Add(run);

    public async Task<bool> TryAddScheduledAsync(OntologyAutomationRunEntity run, CancellationToken cancellationToken)
    {
        if (await context.OntologyAutomationRun.AnyAsync(item => item.PackId == run.PackId &&
                item.AutomationApiName == run.AutomationApiName && item.ScheduledFor == run.ScheduledFor, cancellationToken))
            return false;
        context.OntologyAutomationRun.Add(run);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            context.Entry(run).State = EntityState.Detached;
            return false;
        }
    }

    public Task<DateTime?> LastScheduledForAsync(Guid packId, string automationApiName, CancellationToken cancellationToken) =>
        context.OntologyAutomationRun.AsNoTracking()
            .Where(item => item.PackId == packId && item.AutomationApiName == automationApiName && item.ScheduledFor != null)
            .MaxAsync(item => item.ScheduledFor, cancellationToken);

    public Task<IReadOnlyList<OntologyAutomatedVersion>> ListAutomatedVersionsAsync(CancellationToken cancellationToken) =>
        ListLatestVersionsWithAsync(OntologyDefinitionKind.Automation, cancellationToken);

    public async Task<IReadOnlyList<OntologyAutomatedVersion>> ListLatestVersionsWithAsync(OntologyDefinitionKind kind, CancellationToken cancellationToken)
    {
        // The latest published version per active pack, kept only when it defines automations.
        var latest = await context.OntologyPackVersion.AsNoTracking()
            .Where(version => version.Status == OntologyPackVersionStatus.Published)
            .Join(context.OntologyPack.AsNoTracking().Where(pack => pack.ArchivedAt == null),
                version => version.PackId, pack => pack.Id, (version, pack) => version)
            .GroupBy(version => version.PackId)
            .Select(group => group.OrderByDescending(version => version.Number).Select(version => version.Id).First())
            .ToListAsync(cancellationToken);
        var automated = await context.OntologyDefinition.AsNoTracking()
            .Where(definition => latest.Contains(definition.VersionId) && definition.Kind == kind)
            .Select(definition => definition.VersionId).Distinct().ToListAsync(cancellationToken);
        if (automated.Count == 0) return [];
        var versions = await context.OntologyPackVersion.AsNoTracking().Include(version => version.Definitions)
            .Where(version => automated.Contains(version.Id)).ToListAsync(cancellationToken);
        var packIds = versions.Select(version => version.PackId).ToHashSet();
        var packs = await context.OntologyPack.AsNoTracking().Where(pack => packIds.Contains(pack.Id)).ToDictionaryAsync(pack => pack.Id, cancellationToken);
        return versions.Select(version => new OntologyAutomatedVersion(packs[version.PackId], version)).ToList();
    }

    public async Task<OntologyAutomationRunEntity?> ClaimNextAsync(string owner, DateTime now, TimeSpan lease, CancellationToken cancellationToken)
    {
        var candidate = await context.OntologyAutomationRun.AsNoTracking()
            .Where(run => run.Status == OntologyAutomationRunStatus.Queued && run.NextAttemptAt <= now ||
                run.Status == OntologyAutomationRunStatus.Running && run.LeaseExpiresAt < now)
            .OrderBy(run => run.NextAttemptAt).ThenBy(run => run.Id)
            .Select(run => new { run.Id, run.Status, run.LeaseOwner, run.Attempts })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return null;
        if (context.Database.IsRelational())
        {
            // Conditional on what was read, so two workers never claim the same run.
            var claimed = await context.OntologyAutomationRun
                .Where(run => run.Id == candidate.Id && run.Status == candidate.Status && run.LeaseOwner == candidate.LeaseOwner &&
                    run.Attempts == candidate.Attempts)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(run => run.Status, OntologyAutomationRunStatus.Running)
                    .SetProperty(run => run.LeaseOwner, owner)
                    .SetProperty(run => run.LeaseExpiresAt, now + lease)
                    .SetProperty(run => run.Attempts, run => run.Attempts + 1)
                    .SetProperty(run => run.StartedAt, now), cancellationToken);
            if (claimed == 0) return null;
            return await context.OntologyAutomationRun.AsTracking().SingleAsync(run => run.Id == candidate.Id, cancellationToken);
        }
        var tracked = await context.OntologyAutomationRun.AsTracking().SingleAsync(run => run.Id == candidate.Id, cancellationToken);
        (tracked.Status, tracked.LeaseOwner, tracked.LeaseExpiresAt, tracked.StartedAt) = (OntologyAutomationRunStatus.Running, owner, now + lease, now);
        tracked.Attempts++;
        await context.SaveChangesAsync(cancellationToken);
        return tracked;
    }

    public async Task<IReadOnlyList<OntologyAutomationRunEntity>> ListAsync(
        Guid tenantId, Guid packId, Guid? before, int limit, CancellationToken cancellationToken) =>
        await context.OntologyAutomationRun.AsNoTracking()
            .Where(run => run.TenantId == tenantId && run.PackId == packId && (before == null || run.Id < before))
            .OrderByDescending(run => run.Id).Take(limit).ToListAsync(cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}

public sealed class OntologyIntegrationRepository(CoreDbContext context) : IOntologyIntegrationRepository
{
    public async Task<IReadOnlyList<OntologyOutboundHostEntity>> ListHostsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.OntologyOutboundHost.AsNoTracking().Where(item => item.TenantId == tenantId).OrderBy(item => item.Host).ToListAsync(cancellationToken);

    public Task<bool> IsHostAllowedAsync(Guid tenantId, string host, CancellationToken cancellationToken) =>
        context.OntologyOutboundHost.AnyAsync(item => item.TenantId == tenantId && item.Host == host, cancellationToken);

    public Task<OntologyOutboundHostEntity?> GetHostAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        context.OntologyOutboundHost.AsTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == id, cancellationToken);

    public async Task<IReadOnlyList<OntologyWebhookEntity>> ListWebhooksAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.OntologyWebhook.AsNoTracking().Where(item => item.TenantId == tenantId).OrderBy(item => item.Name).ToListAsync(cancellationToken);

    public Task<OntologyWebhookEntity?> GetWebhookAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        context.OntologyWebhook.AsTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == id, cancellationToken);

    public Task<OntologyWebhookEntity?> GetWebhookByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken) =>
        context.OntologyWebhook.AsNoTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Name == name, cancellationToken);

    public async Task<IReadOnlyList<OntologyConnectorEntity>> ListConnectorsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await context.OntologyConnector.AsNoTracking().Where(item => item.TenantId == tenantId).OrderBy(item => item.Name).ToListAsync(cancellationToken);

    public Task<OntologyConnectorEntity?> GetConnectorAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        context.OntologyConnector.AsTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == id, cancellationToken);

    public Task<OntologyConnectorEntity?> GetConnectorByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken) =>
        context.OntologyConnector.AsNoTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Name == name, cancellationToken);

    public async Task<IReadOnlyList<OntologyConnectorSyncEntity>> ListSyncsAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        await context.OntologyConnectorSync.AsNoTracking().Where(item => item.TenantId == tenantId && item.PackId == packId)
            .OrderBy(item => item.ObjectType).ToListAsync(cancellationToken);

    public Task<OntologyConnectorSyncEntity?> GetSyncAsync(Guid tenantId, Guid packId, string objectType, CancellationToken cancellationToken) =>
        context.OntologyConnectorSync.AsTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.PackId == packId && item.ObjectType == objectType, cancellationToken);

    public async Task<OntologyConnectorSyncEntity?> ClaimNextSyncAsync(DateTime now, DateTime staleBefore, CancellationToken cancellationToken)
    {
        var candidate = await context.OntologyConnectorSync.AsNoTracking()
            .Where(item => item.Status == OntologySourceFileStatus.Queued ||
                item.Status == OntologySourceFileStatus.Indexing && item.UpdatedAt < staleBefore)
            .OrderBy(item => item.UpdatedAt).ThenBy(item => item.Id)
            .Select(item => new { item.Id, item.Status, item.UpdatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return null;
        if (context.Database.IsRelational())
        {
            var claimed = await context.OntologyConnectorSync
                .Where(item => item.Id == candidate.Id && item.Status == candidate.Status && item.UpdatedAt == candidate.UpdatedAt)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.Status, OntologySourceFileStatus.Indexing)
                    .SetProperty(item => item.StartedAt, now)
                    .SetProperty(item => item.UpdatedAt, now), cancellationToken);
            if (claimed == 0) return null;
            return await context.OntologyConnectorSync.AsTracking().SingleAsync(item => item.Id == candidate.Id, cancellationToken);
        }
        var tracked = await context.OntologyConnectorSync.AsTracking().SingleAsync(item => item.Id == candidate.Id, cancellationToken);
        (tracked.Status, tracked.StartedAt, tracked.UpdatedAt) = (OntologySourceFileStatus.Indexing, now, now);
        await context.SaveChangesAsync(cancellationToken);
        return tracked;
    }

    public async Task<IReadOnlyList<OntologyConnectorSyncEntity>> ListStaleSyncsAsync(DateTime syncedBefore, int limit, CancellationToken cancellationToken) =>
        await context.OntologyConnectorSync.AsTracking()
            .Where(item => (item.Status == OntologySourceFileStatus.Indexed || item.Status == OntologySourceFileStatus.Failed) &&
                item.UpdatedAt < syncedBefore)
            .OrderBy(item => item.UpdatedAt).Take(limit).ToListAsync(cancellationToken);

    public void Add(object entity) => context.Add(entity);

    public void Remove(object entity) => context.Remove(entity);

    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }
}

public sealed class AgentEvaluationRepository(CoreDbContext context) : IAgentEvaluationRepository
{
    public async Task<IReadOnlyList<AgentEvaluationSuiteEntity>> ListSuitesAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        await context.AgentEvaluationSuite.AsNoTracking().Include(suite => suite.Cases)
            .Where(suite => suite.TenantId == tenantId && suite.AgentId == agentId && suite.ArchivedAt == null)
            .OrderBy(suite => suite.Name).ToListAsync(cancellationToken);

    public Task<AgentEvaluationSuiteEntity?> GetSuiteAsync(Guid tenantId, Guid agentId, Guid suiteId, CancellationToken cancellationToken) =>
        context.AgentEvaluationSuite.AsTracking().Include(suite => suite.Cases)
            .FirstOrDefaultAsync(suite => suite.TenantId == tenantId && suite.AgentId == agentId && suite.Id == suiteId && suite.ArchivedAt == null,
                cancellationToken);

    public async Task<IReadOnlyList<AgentEvaluationRunEntity>> ListRunsAsync(Guid tenantId, Guid suiteId, int limit, CancellationToken cancellationToken) =>
        await context.AgentEvaluationRun.AsNoTracking().Where(run => run.TenantId == tenantId && run.SuiteId == suiteId)
            .OrderByDescending(run => run.CreatedAt).Take(limit).ToListAsync(cancellationToken);

    public Task<AgentEvaluationRunEntity?> GetRunAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken) =>
        context.AgentEvaluationRun.AsTracking().Include(run => run.Results)
            .FirstOrDefaultAsync(run => run.TenantId == tenantId && run.Id == runId, cancellationToken);

    public async Task<AgentEvaluationRunEntity?> ClaimNextRunAsync(string owner, DateTime now, TimeSpan lease, CancellationToken cancellationToken)
    {
        var candidate = await context.AgentEvaluationRun.AsNoTracking()
            .Where(run => run.Status == AgentEvaluationRunStatus.Queued ||
                run.Status == AgentEvaluationRunStatus.Running && run.LeaseExpiresAt < now)
            .OrderBy(run => run.CreatedAt).Select(run => new { run.Id, run.Status, run.LeaseOwner })
            .FirstOrDefaultAsync(cancellationToken);
        if (candidate is null) return null;
        if (context.Database.IsRelational())
        {
            var claimed = await context.AgentEvaluationRun
                .Where(run => run.Id == candidate.Id && run.Status == candidate.Status && run.LeaseOwner == candidate.LeaseOwner)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(run => run.Status, AgentEvaluationRunStatus.Running)
                    .SetProperty(run => run.LeaseOwner, owner)
                    .SetProperty(run => run.LeaseExpiresAt, now + lease)
                    .SetProperty(run => run.StartedAt, run => run.StartedAt ?? now), cancellationToken);
            if (claimed == 0) return null;
        }
        var tracked = await context.AgentEvaluationRun.AsTracking().Include(run => run.Results).SingleAsync(run => run.Id == candidate.Id, cancellationToken);
        if (!context.Database.IsRelational())
        {
            (tracked.Status, tracked.LeaseOwner, tracked.LeaseExpiresAt) = (AgentEvaluationRunStatus.Running, owner, now + lease);
            tracked.StartedAt ??= now;
            await context.SaveChangesAsync(cancellationToken);
        }
        return tracked;
    }

    public async Task<IReadOnlyList<AgentEvaluationSuiteEntity>> ListScheduledSuitesAsync(CancellationToken cancellationToken) =>
        await context.AgentEvaluationSuite.AsTracking().Include(suite => suite.Cases)
            .Where(suite => suite.ScheduleCron != null && suite.ArchivedAt == null).ToListAsync(cancellationToken);

    public async Task<(string Question, IReadOnlyList<string> Functions, System.Text.Json.JsonDocument? Inputs)?> GetChatRunSourceAsync(
        Guid tenantId, Guid userId, Guid agentId, Guid runId, CancellationToken cancellationToken)
    {
        var run = await context.AgentRun.AsNoTracking()
            .Where(item => item.Id == runId && item.TenantId == tenantId && item.UserId == userId && item.AgentId == agentId && item.UserMessageId != null)
            .Select(item => new { item.UserMessageId, item.SessionId })
            .FirstOrDefaultAsync(cancellationToken);
        if (run is null) return null;
        var question = await context.AgentChatMessage.AsNoTracking()
            .Where(message => message.Id == run.UserMessageId && message.TenantId == tenantId)
            .Select(message => message.Content).FirstOrDefaultAsync(cancellationToken);
        if (question is null) return null;
        var functions = await context.AgentRunStep.AsNoTracking()
            .Where(step => step.RunId == runId && step.Kind == AgentRunStepKind.ToolCall)
            .Select(step => step.Name).Distinct().ToListAsync(cancellationToken);
        var inputs = run.SessionId is Guid sessionId
            ? await context.AgentChatSession.AsNoTracking().Where(session => session.Id == sessionId && session.TenantId == tenantId)
                .Select(session => session.Inputs).FirstOrDefaultAsync(cancellationToken)
            : null;
        return (question, functions, inputs);
    }

    public void Add(object entity) => context.Add(entity);

    public void Remove(object entity) => context.Remove(entity);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
