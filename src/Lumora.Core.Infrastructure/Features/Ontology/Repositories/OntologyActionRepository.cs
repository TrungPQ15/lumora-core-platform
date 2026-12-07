using Lumora.Core.Domain.Enums;
using Lumora.Core.Infrastructure.Persistence;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Lumora.Core.Infrastructure.Repositories;

public sealed class OntologyActionRepository(CoreDbContext context) : IOntologyActionRepository
{
    public void AddProposal(OntologyActionProposalEntity proposal) => context.OntologyActionProposal.Add(proposal);

    public Task<OntologyActionProposalEntity?> GetProposalAsync(Guid tenantId, Guid proposalId, CancellationToken cancellationToken) =>
        context.OntologyActionProposal.AsTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.Id == proposalId, cancellationToken);

    public async Task<IReadOnlyList<OntologyActionProposalEntity>> ListExpiredPendingAsync(
        DateTime now, int limit, CancellationToken cancellationToken) =>
        await context.OntologyActionProposal.AsTracking()
            .Where(item => item.Status == OntologyActionProposalStatus.Pending && item.ExpiresAt <= now)
            .OrderBy(item => item.ExpiresAt).ThenBy(item => item.Id)
            .Take(limit).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<OntologyActionProposalEntity>> ListPendingAsync(
        Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken)
    {
        if (proposalIds.Count == 0) return [];
        var ids = proposalIds.ToArray();
        return await context.OntologyActionProposal.AsTracking()
            .Where(item => item.TenantId == tenantId && ids.Contains(item.Id) && item.Status == OntologyActionProposalStatus.Pending)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<OntologyActionProposalEntity>> ListProposalsAsync(
        Guid tenantId, OntologyProposalFilter filter, CancellationToken cancellationToken)
    {
        var query = context.OntologyActionProposal.AsNoTracking().Where(item => item.TenantId == tenantId);
        if (filter.PackId is { } packId) query = query.Where(item => item.PackId == packId);
        if (filter.Status is { } status) query = query.Where(item => item.Status == status);
        if (filter.SessionId is { } sessionId) query = query.Where(item => item.SessionId == sessionId);
        if (filter.RequestedByUserId is { } userId) query = query.Where(item => item.RequestedByUserId == userId);
        if (filter.RunIds is { } runIds)
        {
            var ids = runIds.ToArray();
            query = query.Where(item => item.RunId != null && ids.Contains(item.RunId.Value));
        }
        return await query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
            .Take(Math.Clamp(filter.Limit, 1, 200)).ToListAsync(cancellationToken);
    }

    public void AddLogEntry(OntologyActionLogEntryEntity entry) => context.OntologyActionLogEntry.Add(entry);

    public void AddAutomationRun(OntologyAutomationRunEntity run) => context.OntologyAutomationRun.Add(run);

    public Task<OntologyActionLogEntryEntity?> GetLogEntryAsync(Guid tenantId, Guid packId, Guid entryId, CancellationToken cancellationToken) =>
        context.OntologyActionLogEntry.AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.PackId == packId && item.Id == entryId, cancellationToken);

    public async Task<IReadOnlyList<OntologyActionLogEntryEntity>> ListLogAsync(
        Guid tenantId, Guid packId, Guid? before, int limit, CancellationToken cancellationToken)
    {
        var query = context.OntologyActionLogEntry.AsNoTracking().Where(item => item.TenantId == tenantId && item.PackId == packId);
        // Version 7 ids made in the same millisecond are not ordered, so pages follow (CreatedAt, Id).
        if (before is { } id)
        {
            var cursor = await query.Where(item => item.Id == id).Select(item => (DateTime?)item.CreatedAt).FirstOrDefaultAsync(cancellationToken);
            if (cursor is null) return [];
            query = query.Where(item => item.CreatedAt < cursor || item.CreatedAt == cursor && item.Id.CompareTo(id) < 0);
        }
        return await query.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
            .Take(Math.Clamp(limit, 1, 100)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlySet<Guid>> RevertedAsync(Guid tenantId, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken)
    {
        if (entryIds.Count == 0) return new HashSet<Guid>();
        var ids = entryIds.ToArray();
        var reverted = await context.OntologyActionLogEntry.AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.RevertsLogId != null && ids.Contains(item.RevertsLogId.Value))
            .Select(item => item.RevertsLogId!.Value)
            .ToListAsync(cancellationToken);
        return reverted.ToHashSet();
    }

    public Task<OntologyObjectEntity?> GetObjectForUpdateAsync(
        Guid tenantId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken) =>
        context.OntologyObject.AsTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.PackId == packId &&
            item.ObjectType == objectType && item.PrimaryKey == primaryKey, cancellationToken);

    public void AddObject(OntologyObjectEntity item) => context.OntologyObject.Add(item);

    public void RemoveObject(OntologyObjectEntity item) => context.OntologyObject.Remove(item);

    public Task<OntologyObjectEditEntity?> GetEditAsync(
        Guid tenantId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken) =>
        context.OntologyObjectEdit.AsTracking().FirstOrDefaultAsync(item => item.TenantId == tenantId && item.PackId == packId &&
            item.ObjectType == objectType && item.PrimaryKey == primaryKey, cancellationToken);

    public async Task<IReadOnlyList<OntologyObjectEditEntity>> ListEditsAsync(
        Guid tenantId, Guid packId, IReadOnlyCollection<string> objectTypes, CancellationToken cancellationToken)
    {
        var types = objectTypes.ToArray();
        return await context.OntologyObjectEdit.AsTracking()
            .Where(item => item.TenantId == tenantId && item.PackId == packId && types.Contains(item.ObjectType))
            .ToListAsync(cancellationToken);
    }

    public void AddEdit(OntologyObjectEditEntity edit) => context.OntologyObjectEdit.Add(edit);

    public void RemoveEdit(OntologyObjectEditEntity edit) => context.OntologyObjectEdit.Remove(edit);

    public async Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        if (userIds.Count == 0) return new Dictionary<Guid, string>();
        var ids = userIds.ToArray();
        // Only members of this tenant are named.
        var users = await context.TenantUser.AsNoTracking()
            .Where(member => member.TenantId == tenantId && ids.Contains(member.UserId))
            .Join(context.User.AsNoTracking(), member => member.UserId, user => user.Id,
                (_, user) => new { user.Id, user.FullName, user.FirstName, user.LastName, user.Email })
            .ToListAsync(cancellationToken);
        return users.GroupBy(user => user.Id).ToDictionary(group => group.Key, group =>
        {
            var user = group.First();
            var name = !string.IsNullOrWhiteSpace(user.FullName) ? user.FullName : $"{user.FirstName} {user.LastName}".Trim();
            return string.IsNullOrWhiteSpace(name) ? user.Email : name;
        });
    }

    public void DiscardChanges() => context.ChangeTracker.Clear();

    public async Task<(int Edits, int Proposals)> DeletePackStateAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken)
    {
        var edits = context.OntologyObjectEdit.Where(item => item.TenantId == tenantId && item.PackId == packId);
        var proposals = context.OntologyActionProposal.Where(item => item.TenantId == tenantId && item.PackId == packId);
        if (context.Database.IsRelational())
            return (await edits.ExecuteDeleteAsync(cancellationToken), await proposals.ExecuteDeleteAsync(cancellationToken));
        var editRows = await edits.ToListAsync(cancellationToken);
        var proposalRows = await proposals.ToListAsync(cancellationToken);
        context.RemoveRange(editRows);
        context.RemoveRange(proposalRows);
        await context.SaveChangesAsync(cancellationToken);
        return (editRows.Count, proposalRows.Count);
    }

    public Task LockPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken) =>
        OntologyPackLocks.AcquireAsync(context, tenantId, packId, cancellationToken);

    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return false;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }
}
