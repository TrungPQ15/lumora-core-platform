using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Enums;

namespace Lumora.Core.Domain.Interfaces;

public sealed record OntologyProposalFilter(
    Guid? PackId = null,
    OntologyActionProposalStatus? Status = null,
    Guid? SessionId = null,
    IReadOnlyCollection<Guid>? RunIds = null,
    Guid? RequestedByUserId = null,
    int Limit = 50);

/// <summary>Proposals, the action log, object edits and tracked object access for the action service.</summary>
public interface IOntologyActionRepository
{
    void AddProposal(OntologyActionProposalEntity proposal);

    // Tracked, for decisions.
    Task<OntologyActionProposalEntity?> GetProposalAsync(Guid tenantId, Guid proposalId, CancellationToken cancellationToken);

    // Tracked pending proposals whose expiry has passed, across tenants (oldest first), for the expiry sweep.
    Task<IReadOnlyList<OntologyActionProposalEntity>> ListExpiredPendingAsync(DateTime now, int limit, CancellationToken cancellationToken);

    // Tracked pending proposals among the given ones.
    Task<IReadOnlyList<OntologyActionProposalEntity>> ListPendingAsync(
        Guid tenantId, IReadOnlyCollection<Guid> proposalIds, CancellationToken cancellationToken);

    // Newest first.
    Task<IReadOnlyList<OntologyActionProposalEntity>> ListProposalsAsync(
        Guid tenantId, OntologyProposalFilter filter, CancellationToken cancellationToken);

    void AddLogEntry(OntologyActionLogEntryEntity entry);

    // Automation runs an applied action starts, saved in the same transaction (an outbox).
    void AddAutomationRun(OntologyAutomationRunEntity run);

    Task<OntologyActionLogEntryEntity?> GetLogEntryAsync(Guid tenantId, Guid packId, Guid entryId, CancellationToken cancellationToken);

    // Newest first by creation time; before is the last entry of the previous page.
    Task<IReadOnlyList<OntologyActionLogEntryEntity>> ListLogAsync(
        Guid tenantId, Guid packId, Guid? before, int limit, CancellationToken cancellationToken);

    // Which of the given apply entries already have a revert entry.
    Task<IReadOnlySet<Guid>> RevertedAsync(Guid tenantId, IReadOnlyCollection<Guid> entryIds, CancellationToken cancellationToken);

    // Tracked, for edits.
    Task<OntologyObjectEntity?> GetObjectForUpdateAsync(
        Guid tenantId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken);

    void AddObject(OntologyObjectEntity item);

    void RemoveObject(OntologyObjectEntity item);

    // Tracked, for updates.
    Task<OntologyObjectEditEntity?> GetEditAsync(
        Guid tenantId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken);

    Task<IReadOnlyList<OntologyObjectEditEntity>> ListEditsAsync(
        Guid tenantId, Guid packId, IReadOnlyCollection<string> objectTypes, CancellationToken cancellationToken);

    void AddEdit(OntologyObjectEditEntity edit);

    void RemoveEdit(OntologyObjectEditEntity edit);

    // Display names (full name, or email) of tenant users, for logs and approval lists.
    Task<IReadOnlyDictionary<Guid, string>> GetUserNamesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken);

    // Forgets pending tracked changes after a failed or rolled-back attempt.
    void DiscardChanges();

    // Saves every pending change at once. False when an object changed since it was read (its Version moved) or a
    // unique key was taken concurrently; nothing is saved then.
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);

    // Deletes the pack's edit patches and proposals (the action log stays); returns (edits, proposals).
    Task<(int Edits, int Proposals)> DeletePackStateAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    // Takes the pack's write lock in the current transaction (shared with re-indexing; released at commit).
    Task LockPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);
}
