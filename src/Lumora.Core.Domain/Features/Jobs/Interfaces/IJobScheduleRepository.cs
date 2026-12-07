using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Domain.Interfaces;

public sealed record JobPerson(Guid UserId, string Email, string? FullName, string? AvatarBlobName);

public sealed record JobRunFilter(
    IReadOnlyCollection<string>? JobKeys, JobRunStatus? Status, bool? Overtime, JobRunTrigger? Trigger, DateTime? From, DateTime? To);

public sealed record JobScheduleChangeFilter(
    IReadOnlyCollection<string>? JobKeys, JobScheduleChangeKind? Kind, DateTime? From, DateTime? To);

public interface IJobScheduleRepository
{
    /// <summary>Every schedule, removed ones included; tracked when <paramref name="forUpdate"/>.</summary>
    Task<IReadOnlyList<JobScheduleEntity>> ListSchedulesAsync(bool forUpdate, CancellationToken cancellationToken);
    /// <summary>The schedule of a job (removed or not), tracked.</summary>
    Task<JobScheduleEntity?> GetScheduleAsync(string jobKey, CancellationToken cancellationToken);
    Task AddScheduleAsync(JobScheduleEntity schedule, CancellationToken cancellationToken);

    /// <summary>
    /// Takes the first due schedule (on schedule and due, or asked to run now) that no live lease holds, for
    /// <paramref name="owner"/> until <paramref name="leaseUntil"/>. Null when none is due or another instance won.
    /// </summary>
    Task<JobScheduleEntity?> ClaimDueAsync(IReadOnlyCollection<string> jobKeys, string owner, DateTime now, DateTime leaseUntil,
        CancellationToken cancellationToken);
    /// <summary>Extends the lease while the owner still holds it; false when it was lost.</summary>
    Task<bool> RenewLeaseAsync(Guid scheduleId, string owner, DateTime leaseUntil, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<JobRunEntity?> GetRunAsync(Guid runId, CancellationToken cancellationToken);
    Task<IReadOnlyList<JobRunEntity>> ListRunsByIdAsync(IEnumerable<Guid> runIds, CancellationToken cancellationToken);
    Task AddRunAsync(JobRunEntity run, CancellationToken cancellationToken);
    /// <summary>Marks the job's runs still shown as running, other than <paramref name="except"/>, as interrupted.</summary>
    Task<int> InterruptRunningAsync(string jobKey, Guid except, DateTime now, CancellationToken cancellationToken);
    Task<IReadOnlyList<JobRunEntity>> RecentRunsAsync(string jobKey, int count, CancellationToken cancellationToken);
    Task<(IReadOnlyList<JobRunEntity> Items, int Total)> ListRunsAsync(JobRunFilter filter, int skip, int take,
        CancellationToken cancellationToken);
    Task<int> CountRunsAsync(JobRunFilter filter, CancellationToken cancellationToken);
    /// <summary>Deletes finished runs that started before <paramref name="before"/>; returns how many.</summary>
    Task<int> DeleteRunsBeforeAsync(DateTime before, CancellationToken cancellationToken);

    Task AddChangeAsync(JobScheduleChangeEntity change, CancellationToken cancellationToken);
    Task<(IReadOnlyList<JobScheduleChangeEntity> Items, int Total)> ListChangesAsync(JobScheduleChangeFilter filter, int skip,
        int take, CancellationToken cancellationToken);
    Task<int> CountChangesAsync(JobScheduleChangeFilter filter, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<JobSettingsEntity?> GetSettingsAsync(CancellationToken cancellationToken);
    Task AddSettingsAsync(JobSettingsEntity settings, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, JobPerson>> PeopleAsync(IEnumerable<Guid> userIds, CancellationToken cancellationToken);
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
