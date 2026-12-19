using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Agents.Commands;
using Lumora.Core.Application.Features.Agents.Interfaces;
using Lumora.Core.Application.Features.DataLifecycle;
using Lumora.Core.Application.Features.Files;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lumora.Core.Infrastructure.Features.DataLifecycle;

/// <summary>Shared steps of Core's deletion handlers (deletion and retention, 2026-11-26).</summary>
internal static class Purge
{
    public static readonly Result NotSupported = Result.Failure(new(Application.Errors.ErrorCode.BAD_REQUEST,
        "Its owner deletes this from where it is used.", Application.Errors.ErrorType.Validation));

    /// <summary>Deletes rows with one statement (dependants follow by database cascade); the in-memory test provider removes them.</summary>
    public static async Task DeleteAsync<T>(CoreDbContext db, IQueryable<T> rows, CancellationToken cancellationToken) where T : class
    {
        if (db.Database.IsRelational()) await rows.ExecuteDeleteAsync(cancellationToken);
        else
        {
            db.RemoveRange(await rows.ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Releases files no record uses any more (bytes deleted, the file row marked deleted).</summary>
    public static async Task ReleaseAsync(IFileService files, IEnumerable<(Guid TenantId, Guid FileId)> ids, CancellationToken cancellationToken)
    {
        foreach (var (tenantId, fileId) in ids.Distinct())
            await files.ReleaseAsync(tenantId, fileId, cancellationToken);
    }

    /// <summary>Best effort: a provider conversation left behind is only storage on the provider's side.</summary>
    public static async Task DeleteConversationsAsync(IAgentProviderResourceCleanupService provider, IEnumerable<string> ids, ILogger logger,
        CancellationToken cancellationToken)
    {
        foreach (var id in ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct())
        {
            try { await provider.DeleteConversationAsync(id, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Operation {Operation} failed. ErrorType={ErrorType}", "PurgeProviderConversation", exception.GetType().Name);
            }
        }
    }

    public static IQueryable<T> Due<T>(IQueryable<T> rows, Func<IQueryable<T>, IQueryable<T>> filter) => filter(rows);
}

/// <summary>Agents: the trash is "archived". Removes conversations, files, knowledge, groups it coordinates, runs.</summary>
public sealed class AgentDeletableHandler(CoreDbContext db, IAgentCommandService agents, IAgentChatAttachmentService attachments,
    IAgentKnowledgeFileDeletionService knowledge, IAgentProviderResourceCleanupService provider, IFileService files,
    ILogger<AgentDeletableHandler> logger) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var agent = await db.Agent.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (agent is null) return null;
        var sessions = db.AgentChatSession.IgnoreQueryFilters().Where(x => x.TenantId == agent.TenantId && x.AgentId == id);
        return new(agent.Name,
        [
            new(DeletionImpactKeys.Conversations, await sessions.LongCountAsync(cancellationToken)),
            new(DeletionImpactKeys.Messages, await db.AgentChatMessage.IgnoreQueryFilters()
                .LongCountAsync(x => x.TenantId == agent.TenantId && sessions.Any(session => session.Id == x.SessionId), cancellationToken)),
            new(DeletionImpactKeys.KnowledgeFiles, await db.AgentKnowledgeFile
                .LongCountAsync(x => x.TenantId == agent.TenantId && x.AgentId == id && x.Status != KnowledgeFileStatus.Deleted, cancellationToken)),
            new(DeletionImpactKeys.Files, await db.AgentChatAttachment.IgnoreQueryFilters()
                .LongCountAsync(x => x.TenantId == agent.TenantId && x.AgentId == id, cancellationToken)),
            new(DeletionImpactKeys.AgentGroups, await db.AgentGroup.IgnoreQueryFilters()
                .LongCountAsync(x => x.TenantId == agent.TenantId && x.CoordinatorAgentId == id, cancellationToken)),
        ], DeletedAt: agent.ArchivedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.Agent.AsNoTracking()
            .Where(x => x.ArchivedAt != null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.Name, DeletedAt = x.ArchivedAt!.Value, DeletedByUserId = null });

    public Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) =>
        agents.ArchiveAsync(new ArchiveAgentCommand(id, tenantId!.Value), cancellationToken);

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var result = await agents.RestoreAsync(id, tenantId!.Value, cancellationToken);
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error!);
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var agent = await db.Agent.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (agent is null) return;
        var tenant = agent.TenantId;
        // Outside the database first: attachments' bytes, knowledge on the provider, provider conversations.
        await attachments.ReleaseForAgentAsync(tenant, id, cancellationToken);
        foreach (var fileId in await db.AgentKnowledgeFile.AsNoTracking()
                     .Where(x => x.TenantId == tenant && x.AgentId == id && x.Status != KnowledgeFileStatus.Deleted)
                     .Select(x => x.Id).ToListAsync(cancellationToken))
            await knowledge.DeleteForRetentionAsync(tenant, id, fileId, cancellationToken);
        await Purge.DeleteConversationsAsync(provider, await db.AgentChatSession.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenant && x.AgentId == id).Select(x => x.ProviderConversationId).ToListAsync(cancellationToken), logger, cancellationToken);
        var groupFiles = await db.AgentGroupAttachment.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenant && db.AgentGroup.IgnoreQueryFilters().Any(group => group.Id == x.GroupId && group.CoordinatorAgentId == id))
            .Select(x => new { x.TenantId, x.FileId }).ToListAsync(cancellationToken);
        var knowledgeFiles = await db.AgentKnowledgeFile.AsNoTracking().Where(x => x.TenantId == tenant && x.AgentId == id)
            .Select(x => new { x.TenantId, x.FileId }).ToListAsync(cancellationToken);
        // Photos and files of its messaging channels (2026-12-19), whose rows go with the channels.
        var channelFiles = await db.Set<ChannelAttachmentEntity>().AsNoTracking()
            .Where(x => x.TenantId == tenant && x.AgentId == id && (x.FileId != null || x.ProviderFileId != null))
            .Select(x => new { x.TenantId, x.FileId, x.ProviderFileId }).ToListAsync(cancellationToken);
        foreach (var providerFileId in channelFiles.Select(x => x.ProviderFileId).OfType<string>().Distinct())
        {
            try { await provider.DeleteFileAsync(providerFileId, cancellationToken); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("A staged channel file was not deleted. ErrorType={ErrorType}", exception.GetType().Name);
            }
        }
        await Purge.DeleteAsync(db, db.Agent.Where(x => x.TenantId == tenant && x.Id == id), cancellationToken);
        await Purge.ReleaseAsync(files, groupFiles.Select(x => (x.TenantId, x.FileId))
            .Concat(knowledgeFiles.Select(x => (x.TenantId, x.FileId)))
            .Concat(channelFiles.Where(x => x.FileId != null).Select(x => (x.TenantId, x.FileId!.Value))), cancellationToken);
    }
}

/// <summary>Ontology packs: the trash is "archived". Agents keep running without it (their pack is cleared).</summary>
public sealed class OntologyPackDeletableHandler(CoreDbContext db, IFileService files) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var pack = await db.OntologyPack.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (pack is null) return null;
        return new(pack.DisplayName,
        [
            new(DeletionImpactKeys.Versions, await db.OntologyPackVersion.LongCountAsync(x => x.TenantId == pack.TenantId && x.PackId == id, cancellationToken)),
            new(DeletionImpactKeys.Objects, await db.OntologyObject.LongCountAsync(x => x.TenantId == pack.TenantId && x.PackId == id, cancellationToken)),
            new(DeletionImpactKeys.Files, await db.OntologySourceFile.LongCountAsync(x => x.TenantId == pack.TenantId && x.PackId == id, cancellationToken)),
            new(DeletionImpactKeys.AgentsUnlinked, await db.Agent.LongCountAsync(x => x.TenantId == pack.TenantId &&
                x.Ontologies.Any(item => item.PackId == id), cancellationToken)),
        ], pack.SystemKey is null ? null : DeletionBlockers.SystemPack, pack.ArchivedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.OntologyPack.AsNoTracking()
            .Where(x => x.ArchivedAt != null && x.SystemKey == null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.DisplayName, DeletedAt = x.ArchivedAt!.Value, DeletedByUserId = null });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var pack = await db.OntologyPack.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (pack is null) return Result.Failure(DataLifecycleErrors.NotFound);
        pack.ArchivedAt ??= DateTime.UtcNow;
        pack.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var pack = await db.OntologyPack.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (pack is null) return Result.Failure(DataLifecycleErrors.NotFound);
        pack.ArchivedAt = null;
        pack.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var pack = await db.OntologyPack.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (pack is null || pack.SystemKey is not null) return;
        var tenant = pack.TenantId;
        var versionIds = await db.OntologyPackVersion.Where(x => x.TenantId == tenant && x.PackId == id).Select(x => x.Id).ToListAsync(cancellationToken);
        // Links that survive the pack: agents lose it, past runs forget the version they read.
        db.AgentOntologyPack.RemoveRange(await db.AgentOntologyPack.AsTracking().Where(x => x.TenantId == tenant && x.PackId == id)
            .ToListAsync(cancellationToken));
        foreach (var agent in await db.Agent.AsTracking().Where(x => x.TenantId == tenant &&
                     (x.LegacyOntologyPackId == id || x.LegacyOntologyExtraPackIds.Contains(id))).ToListAsync(cancellationToken))
        {
            if (agent.LegacyOntologyPackId == id) (agent.LegacyOntologyPackId, agent.LegacyOntologyPackVersionId) = (null, null);
            agent.LegacyOntologyExtraPackIds = agent.LegacyOntologyExtraPackIds.Where(packId => packId != id).ToList();
        }
        foreach (var run in await db.AgentRun.IgnoreQueryFilters().AsTracking().Where(x => x.TenantId == tenant &&
                     (x.OntologyPackVersionIds.Any(version => versionIds.Contains(version)) ||
                      (x.LegacyOntologyPackVersionId != null && versionIds.Contains(x.LegacyOntologyPackVersionId.Value))))
                     .ToListAsync(cancellationToken))
        {
            run.OntologyPackVersionIds = run.OntologyPackVersionIds.Where(version => !versionIds.Contains(version)).ToList();
            if (run.LegacyOntologyPackVersionId is { } legacy && versionIds.Contains(legacy)) run.LegacyOntologyPackVersionId = null;
        }
        await db.SaveChangesAsync(cancellationToken);
        var fileIds = await db.OntologySourceFile.Where(x => x.TenantId == tenant && x.PackId == id).Select(x => x.FileId).ToListAsync(cancellationToken);
        fileIds.AddRange(new[] { pack.ModelFileId, pack.MappingFileId }.OfType<Guid>());
        await Purge.DeleteAsync(db, db.OntologyPack.Where(x => x.TenantId == tenant && x.Id == id), cancellationToken);
        await Purge.ReleaseAsync(files, fileIds.Select(fileId => (tenant, fileId)), cancellationToken);
    }
}

/// <summary>Evaluation suites: the trash is "archived". Removes cases, runs and results.</summary>
public sealed class EvaluationSuiteDeletableHandler(CoreDbContext db) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var suite = await db.AgentEvaluationSuite.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (suite is null) return null;
        return new(suite.Name,
        [
            new(DeletionImpactKeys.EvaluationCases, await db.AgentEvaluationCase.LongCountAsync(x => x.SuiteId == id, cancellationToken)),
            new(DeletionImpactKeys.Runs, await db.AgentEvaluationRun.LongCountAsync(x => x.SuiteId == id, cancellationToken)),
        ], DeletedAt: suite.ArchivedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.AgentEvaluationSuite.AsNoTracking()
            .Where(x => x.ArchivedAt != null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.Name, DeletedAt = x.ArchivedAt!.Value, DeletedByUserId = null });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) =>
        await SetAsync(tenantId, id, DateTime.UtcNow, cancellationToken);

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) =>
        await SetAsync(tenantId, id, null, cancellationToken);

    private async Task<Result> SetAsync(Guid? tenantId, Guid id, DateTime? archivedAt, CancellationToken cancellationToken)
    {
        var suite = await db.AgentEvaluationSuite.AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, cancellationToken);
        if (suite is null) return Result.Failure(DataLifecycleErrors.NotFound);
        suite.ArchivedAt = archivedAt;
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken) =>
        await Purge.DeleteAsync(db, db.AgentEvaluationSuite.Where(x => x.Id == id && (tenantId == null || x.TenantId == tenantId)), cancellationToken);
}

/// <summary>A person's agent groups: deleted by their owner (no trash list); the retention removes them for good.</summary>
public sealed class AgentGroupDeletableHandler(CoreDbContext db, IFileService files) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var group = await db.AgentGroup.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (group is null) return null;
        return new(group.Name,
        [
            new(DeletionImpactKeys.Conversations, await db.AgentGroupConversation.IgnoreQueryFilters()
                .LongCountAsync(x => x.TenantId == group.TenantId && x.GroupId == id, cancellationToken)),
        ], DeletedAt: group.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.AgentGroup.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.DeletedAt != null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.Name, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.OwnerUserId });

    public Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) => Task.FromResult(Purge.NotSupported);
    public Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) => Task.FromResult(Purge.NotSupported);

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var fileIds = await db.AgentGroupAttachment.IgnoreQueryFilters().Where(x => x.GroupId == id && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new { x.TenantId, x.FileId }).ToListAsync(cancellationToken);
        await Purge.DeleteAsync(db, db.AgentGroup.IgnoreQueryFilters().Where(x => x.Id == id && (tenantId == null || x.TenantId == tenantId)), cancellationToken);
        await Purge.ReleaseAsync(files, fileIds.Select(x => (x.TenantId, x.FileId)), cancellationToken);
    }
}

/// <summary>A person's conversations with an agent: deleted by their owner; the retention removes them for good.</summary>
public sealed class ConversationDeletableHandler(CoreDbContext db, IFileService files, IAgentProviderResourceCleanupService provider,
    ILogger<ConversationDeletableHandler> logger) : IDeletableHandler
{
    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var session = await db.AgentChatSession.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (session is null) return null;
        return new(session.Title,
        [
            new(DeletionImpactKeys.Messages, await db.AgentChatMessage.IgnoreQueryFilters()
                .LongCountAsync(x => x.TenantId == session.TenantId && x.SessionId == id, cancellationToken)),
        ], DeletedAt: session.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.AgentChatSession.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.DeletedAt != null && (tenantId == null || x.TenantId == tenantId))
            .Select(x => new TrashRow { Id = x.Id, TenantId = x.TenantId, Name = x.Title, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.UserId });

    public Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) => Task.FromResult(Purge.NotSupported);
    public Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken) => Task.FromResult(Purge.NotSupported);

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var session = await db.AgentChatSession.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && (tenantId == null || x.TenantId == tenantId), cancellationToken);
        if (session is null) return;
        await Purge.DeleteConversationsAsync(provider, [session.ProviderConversationId], logger, cancellationToken);
        var fileIds = await db.AgentChatAttachment.IgnoreQueryFilters().Where(x => x.TenantId == session.TenantId && x.SessionId == id)
            .Select(x => x.FileId).ToListAsync(cancellationToken);
        await Purge.DeleteAsync(db, db.AgentChatSession.IgnoreQueryFilters().Where(x => x.TenantId == session.TenantId && x.Id == id), cancellationToken);
        await Purge.ReleaseAsync(files, fileIds.Select(fileId => (session.TenantId, fileId)), cancellationToken);
    }
}

/// <summary>
/// Accounts (platform). In the trash the account cannot sign in. Removes memberships, conversations, files, attempts,
/// progress and every other personal record; what the person created for a tenant stays, without its author (DR-D4).
/// An account with a subscription still running is not deleted (DR-D6).
/// </summary>
public sealed class UserDeletableHandler(CoreDbContext db, IFileService files, IAgentProviderResourceCleanupService provider,
    ILogger<UserDeletableHandler> logger, TimeProvider? clock = null) : IDeletableHandler
{
    private DateTime Now => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var user = await db.User.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null) return null;
        var now = Now;
        var subscribed = await db.Subscription.AnyAsync(x => x.UserId == id && x.ExpiresAt > now, cancellationToken);
        return new(user.Email,
        [
            new(DeletionImpactKeys.Tenants, await db.TenantUser.LongCountAsync(x => x.UserId == id, cancellationToken)),
            new(DeletionImpactKeys.Conversations, await db.AgentChatSession.IgnoreQueryFilters().LongCountAsync(x => x.UserId == id, cancellationToken)),
            new(DeletionImpactKeys.Files, await db.AgentChatAttachment.IgnoreQueryFilters().LongCountAsync(x => x.UserId == id, cancellationToken)),
            new(DeletionImpactKeys.Payments, await db.Payment.LongCountAsync(x => x.UserId == id, cancellationToken)),
            new(DeletionImpactKeys.SupportTickets, await db.Set<SupportTicketEntity>().LongCountAsync(x => x.RequesterUserId == id, cancellationToken)),
        ], subscribed ? DeletionBlockers.ActiveSubscription : null, user.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.User.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.DeletedAt != null)
            .Select(x => new TrashRow { Id = x.Id, TenantId = null, Name = x.Email, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.DeletedByUserId });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var user = await db.User.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (user is null) return Result.Failure(DataLifecycleErrors.NotFound);
        (user.DeletedAt, user.DeletedByUserId, user.IsActive) = (Now, actorUserId, false);
        await db.SaveChangesAsync(cancellationToken);
        // Signed out everywhere: refresh tokens and remembered devices go now.
        await Purge.DeleteAsync(db, db.RefreshToken.Where(x => x.UserId == id), cancellationToken);
        await Purge.DeleteAsync(db, db.DeviceSession.Where(x => x.UserId == id), cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var user = await db.User.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt != null, cancellationToken);
        if (user is null) return Result.Failure(DataLifecycleErrors.NotFound);
        // Back as an inactive account: an administrator activates it.
        (user.DeletedAt, user.DeletedByUserId) = (null, null);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        if (!await db.User.IgnoreQueryFilters().AnyAsync(x => x.Id == id, cancellationToken)) return;
        await Purge.DeleteConversationsAsync(provider, await db.AgentChatSession.IgnoreQueryFilters().Where(x => x.UserId == id)
            .Select(x => x.ProviderConversationId).ToListAsync(cancellationToken), logger, cancellationToken);
        var chatFiles = await db.AgentChatAttachment.IgnoreQueryFilters().Where(x => x.UserId == id)
            .Select(x => new { x.TenantId, x.FileId }).ToListAsync(cancellationToken);
        var groupFiles = await db.AgentGroupAttachment.IgnoreQueryFilters().Where(x => x.UserId == id)
            .Select(x => new { x.TenantId, x.FileId }).ToListAsync(cancellationToken);
        await Purge.DeleteAsync(db, db.User.IgnoreQueryFilters().Where(x => x.Id == id), cancellationToken);
        await Purge.ReleaseAsync(files, chatFiles.Concat(groupFiles).Select(x => (x.TenantId, x.FileId)), cancellationToken);
    }
}

/// <summary>
/// Tenants (platform). In the trash the tenant is inactive. Removes everything the tenant owns, in Core and in the
/// product; its files' bytes are deleted from storage. A tenant billing a subscription still running is not deleted.
/// </summary>
public sealed class TenantDeletableHandler(CoreDbContext db, AgentDeletableHandler agentPurge, IPrivateBlobStorageService storage,
    ILogger<TenantDeletableHandler> logger, TimeProvider? clock = null) : IDeletableHandler
{
    // Audit logs and deletion records are kept (DR-D5); every other table with a TenantId column is cleared.
    private static readonly HashSet<string> Kept = new(StringComparer.Ordinal) { "AuditLogs", "PaymentAuditLogs", "DataPurgeRequests", "__EFMigrationsHistory" };

    private DateTime Now => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (tenant is null) return null;
        var now = Now;
        var billing = await db.Subscription.AnyAsync(x => x.TenantId == id && x.ExpiresAt > now, cancellationToken);
        return new(tenant.DisplayName ?? tenant.Name,
        [
            new(DeletionImpactKeys.Members, await db.TenantUser.LongCountAsync(x => x.TenantId == id, cancellationToken)),
            new(DeletionImpactKeys.Agents, await db.Agent.LongCountAsync(x => x.TenantId == id, cancellationToken)),
            new(DeletionImpactKeys.Conversations, await db.AgentChatSession.IgnoreQueryFilters().LongCountAsync(x => x.TenantId == id, cancellationToken)),
            new(DeletionImpactKeys.OntologyPacks, await db.OntologyPack.LongCountAsync(x => x.TenantId == id, cancellationToken)),
            new(DeletionImpactKeys.Files, await db.File.LongCountAsync(x => x.TenantId == id, cancellationToken)),
            new(DeletionImpactKeys.Payments, await db.Payment.LongCountAsync(x => x.TenantId == id, cancellationToken)),
        ], billing ? DeletionBlockers.ActiveSubscription : null, tenant.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.Tenant.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.DeletedAt != null)
            .Select(x => new TrashRow { Id = x.Id, TenantId = null, Name = x.DisplayName ?? x.Name, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.DeletedByUserId });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (tenant is null) return Result.Failure(DataLifecycleErrors.NotFound);
        (tenant.DeletedAt, tenant.DeletedByUserId, tenant.IsActive, tenant.UpdatedAt) = (Now, actorUserId, false, Now);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var tenant = await db.Tenant.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt != null, cancellationToken);
        if (tenant is null) return Result.Failure(DataLifecycleErrors.NotFound);
        (tenant.DeletedAt, tenant.DeletedByUserId, tenant.IsActive, tenant.UpdatedAt) = (null, null, true, Now);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        if (!await db.Tenant.IgnoreQueryFilters().AnyAsync(x => x.Id == id, cancellationToken)) return;
        // Provider-side resources of every agent (knowledge, conversations), then every stored file's bytes.
        foreach (var agentId in await db.Agent.Where(x => x.TenantId == id).Select(x => x.Id).ToListAsync(cancellationToken))
            await agentPurge.PurgeAsync(id, agentId, cancellationToken);
        foreach (var file in await db.File.Include(x => x.Artifacts).Where(x => x.TenantId == id).ToListAsync(cancellationToken))
        {
            try
            {
                foreach (var artifact in file.Artifacts.Where(artifact => artifact.BlobName is not null))
                    await storage.DeleteIfExistsAsync(artifact.BlobName!, cancellationToken);
                await storage.DeleteIfExistsAsync(file.BlobName, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Operation {Operation} failed. FileId={FileId}, ErrorType={ErrorType}", "PurgeTenantFile", file.Id, exception.GetType().Name);
            }
        }
        if (!db.Database.IsRelational())
        {
            await Purge.DeleteAsync(db, db.Tenant.IgnoreQueryFilters().Where(x => x.Id == id), cancellationToken);
            return;
        }
        // Links kept by the remaining restrictions are cleared first, then every tenant-scoped table (Core and product)
        // is emptied for this tenant, repeating while foreign keys between them still hold rows back.
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Agents\" SET \"OntologyPackId\" = NULL, \"OntologyPackVersionId\" = NULL WHERE \"TenantId\" = {0}", [id], cancellationToken);
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"AgentRuns\" SET \"OntologyPackVersionId\" = NULL WHERE \"TenantId\" = {0}", [id], cancellationToken);
        var tables = await db.Database.SqlQueryRaw<string>(
            "SELECT table_name AS \"Value\" FROM information_schema.columns WHERE table_schema = 'public' AND column_name = 'TenantId'")
            .ToListAsync(cancellationToken);
        var remaining = tables.Where(table => !Kept.Contains(table)).ToList();
        for (var pass = 0; pass < 10 && remaining.Count > 0; pass++)
        {
            var failed = new List<string>();
            foreach (var table in remaining)
            {
                try
                {
#pragma warning disable EF1002 // Table names come from the database catalog, never from input.
                    await db.Database.ExecuteSqlRawAsync($"DELETE FROM \"{table.Replace("\"", "\"\"")}\" WHERE \"TenantId\" = {{0}}", [id], cancellationToken);
#pragma warning restore EF1002
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failed.Add(table);
                }
            }
            if (failed.Count == remaining.Count) break;
            remaining = failed;
        }
        await Purge.DeleteAsync(db, db.Tenant.IgnoreQueryFilters().Where(x => x.Id == id), cancellationToken);
    }
}

/// <summary>AI models (platform). In the trash the model is disabled. Removes agents' choice of it, its runs and usage records.</summary>
public sealed class AiModelDeletableHandler(CoreDbContext db, TimeProvider? clock = null) : IDeletableHandler
{
    private DateTime Now => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    public async Task<DeletionPreview?> PreviewAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken)
    {
        var model = await db.AiModelDeployment.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (model is null) return null;
        return new(model.DisplayName,
        [
            new(DeletionImpactKeys.Agents, await db.AgentDeploymentModel.Select(x => new { x.AiModelDeploymentId, x.AgentId })
                .Where(x => x.AiModelDeploymentId == id).Select(x => x.AgentId).Distinct().LongCountAsync(cancellationToken)),
            new(DeletionImpactKeys.Runs, await db.AgentRun.IgnoreQueryFilters().LongCountAsync(x => x.AiModelDeploymentId == id, cancellationToken)),
            new(DeletionImpactKeys.UsageRecords, await db.AiUsageRecord.LongCountAsync(x => x.AiModelDeploymentId == id, cancellationToken)),
        ], DeletedAt: model.DeletedAt);
    }

    public IQueryable<TrashRow> Trash(Guid? tenantId) =>
        db.AiModelDeployment.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.DeletedAt != null)
            .Select(x => new TrashRow { Id = x.Id, TenantId = null, Name = x.DisplayName, DeletedAt = x.DeletedAt!.Value, DeletedByUserId = x.DeletedByUserId });

    public async Task<Result> TrashAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var model = await db.AiModelDeployment.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (model is null) return Result.Failure(DataLifecycleErrors.NotFound);
        (model.DeletedAt, model.DeletedByUserId, model.IsEnabled, model.IsDefault, model.UpdatedAt) = (Now, actorUserId, false, false, Now);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> RestoreAsync(Guid? tenantId, Guid id, Guid actorUserId, CancellationToken cancellationToken)
    {
        var model = await db.AiModelDeployment.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(x => x.Id == id && x.DeletedAt != null, cancellationToken);
        if (model is null) return Result.Failure(DataLifecycleErrors.NotFound);
        // Back disabled: an administrator turns it on again.
        (model.DeletedAt, model.DeletedByUserId, model.UpdatedAt) = (null, null, Now);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task PurgeAsync(Guid? tenantId, Guid id, CancellationToken cancellationToken) =>
        await Purge.DeleteAsync(db, db.AiModelDeployment.IgnoreQueryFilters().Where(x => x.Id == id), cancellationToken);
}
