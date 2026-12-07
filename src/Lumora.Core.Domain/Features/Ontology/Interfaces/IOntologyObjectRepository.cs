using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public enum OntologyFilterOperator
{
    Equals = 1,
    NotEquals = 2,
    GreaterThan = 3,
    GreaterOrEqual = 4,
    LessThan = 5,
    LessOrEqual = 6,
    Contains = 7,
    In = 8,
    IsNull = 9,
    IsNotNull = 10
}

// How a property's values compare: numbers numerically, dates and timestamps as ISO text, the rest as text.
public enum OntologyValueKind
{
    Text = 1,
    Number = 2,
    Boolean = 3,
    Date = 4,
    TextArray = 5
}

public enum OntologyAggregateFunction
{
    Count = 1,
    Sum = 2,
    Average = 3,
    Min = 4,
    Max = 5
}

/// <summary>A predicate on one property; values are normalized invariant strings (numbers, ISO dates, "true").</summary>
public sealed record OntologyObjectFilter(
    string Property, OntologyFilterOperator Operator, OntologyValueKind Kind, IReadOnlyList<string> Values);

public sealed record OntologyObjectSort(string Property, OntologyValueKind Kind, bool Descending);

public sealed record OntologyObjectQuery(
    Guid TenantId,
    Guid PackId,
    string ObjectType,
    IReadOnlyList<OntologyObjectFilter> Filters,
    OntologyObjectSort? Sort,
    int Limit,
    string? AfterPrimaryKey = null);

public sealed record OntologyAggregateRow(string? Group, long Count, decimal? Value);

public interface IOntologyObjectRepository
{
    // At most query.Limit objects matching every filter, ordered by the sort then the primary key.
    Task<IReadOnlyList<OntologyObjectEntity>> QueryAsync(OntologyObjectQuery query, CancellationToken cancellationToken);

    // Groups (at most 50, largest first) or one ungrouped row.
    Task<IReadOnlyList<OntologyAggregateRow>> AggregateAsync(
        OntologyObjectQuery query, OntologyAggregateFunction function, string? property, string? groupBy,
        CancellationToken cancellationToken);

    Task<OntologyObjectEntity?> GetAsync(
        Guid tenantId, Guid packId, string objectType, string primaryKey, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<string, int>> CountByTypeAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    // Replaces every object the source file produced with the given rows, in one transaction.
    // Runs the work in a transaction holding the pack's write lock (the one actions take), so edit patches read inside
    // it cannot change before the rows are replaced.
    Task RunWithPackLockAsync(Guid tenantId, Guid packId, Func<CancellationToken, Task> work, CancellationToken cancellationToken);

    // Deletes every object of the pack (file-backed and native); returns how many.
    Task<int> DeleteForPackAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    Task ReplaceForSourceAsync(
        Guid tenantId, Guid sourceFileId, IReadOnlyList<OntologyObjectEntity> objects, CancellationToken cancellationToken);

    // Replaces every object of an External type (only its connector sync writes them), in one transaction.
    Task ReplaceForTypeAsync(
        Guid tenantId, Guid packId, string objectType, IReadOnlyList<OntologyObjectEntity> objects, CancellationToken cancellationToken);
}

public interface IOntologySourceFileRepository
{
    Task<IReadOnlyList<OntologySourceFileEntity>> ListAsync(Guid tenantId, Guid packId, CancellationToken cancellationToken);

    // Tracked, for updates.
    Task<OntologySourceFileEntity?> GetAsync(Guid tenantId, Guid packId, Guid fileId, CancellationToken cancellationToken);

    // Claims the oldest queued file (or one whose indexing stalled before staleBefore) by moving it to Indexing; only one
    // caller wins a file. Tracked; null when there is nothing to claim.
    Task<OntologySourceFileEntity?> ClaimNextQueuedAsync(DateTime now, DateTime staleBefore, CancellationToken cancellationToken);

    // Tracked, for updates.
    Task<OntologySourceFileEntity?> GetByNameAsync(Guid tenantId, Guid packId, string fileName, CancellationToken cancellationToken);

    void Add(OntologySourceFileEntity file);

    void Remove(OntologySourceFileEntity file);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
