using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Jobs;

/// <summary>A run the scheduler took: the job to resolve and run, and the rows to finish afterwards.</summary>
public sealed record JobClaim(Guid ScheduleId, Guid RunId, JobRegistration Job, JobRunTrigger Trigger, DateTime StartedAt);

public interface IJobRunner
{
    /// <summary>Assigns declared jobs that ask for it and were never assigned; fills a missing next run. Returns how many it assigned.</summary>
    Task<int> AssignDefaultsAsync(CancellationToken cancellationToken);
    /// <summary>Takes one due job (on schedule or asked to run now) and records its run; null when none is due.</summary>
    Task<JobClaim?> ClaimNextAsync(string owner, CancellationToken cancellationToken);
    /// <summary>
    /// When the scheduler should next look (BW-D5): now when a job is due or asked to run now, else the earliest next run
    /// (or lease end, for a job another instance holds). Null when no job is scheduled.
    /// </summary>
    Task<DateTime?> NextDueAsync(CancellationToken cancellationToken);
    /// <summary>Keeps the job held while it runs; false when another instance took it over.</summary>
    Task<bool> RenewLeaseAsync(JobClaim claim, string owner, CancellationToken cancellationToken);
    /// <summary>Records how the run ended and releases the job.</summary>
    Task CompleteAsync(JobClaim claim, string owner, JobRunStatus status, JobRunResult? result, string? errorType,
        CancellationToken cancellationToken);
}

/// <summary>
/// The scheduler's database side. A job is held with a lease (renewed while it runs) so two API instances never run it
/// together; a run whose instance stopped is marked Interrupted when the job is next taken. Missed runs are not caught
/// up: the next run is always the next matching time after now.
/// </summary>
public sealed class JobRunner(IJobScheduleRepository repository, JobCatalog catalog, TimeProvider? clock = null) : IJobRunner
{
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<int> AssignDefaultsAsync(CancellationToken cancellationToken)
    {
        var schedules = await repository.ListSchedulesAsync(true, cancellationToken);
        var zone = JobCron.ZoneOrDefault((await repository.GetSettingsAsync(cancellationToken))?.TimeZone);
        var known = schedules.Select(schedule => schedule.JobKey).ToHashSet(StringComparer.Ordinal);
        var now = Now;
        var assigned = 0;
        var changed = false;
        foreach (var job in catalog.Jobs.Select(job => job.Definition).Where(job => job.AssignByDefault && !known.Contains(job.Key)))
        {
            var cron = JobCron.Normalize(job.DefaultCron);
            await repository.AddScheduleAsync(new JobScheduleEntity
            {
                JobKey = job.Key,
                Cron = cron,
                IsEnabled = true,
                CreatedAt = now,
                UpdatedAt = now,
                NextRunAt = JobCron.Parse(cron, zone, out _) is { } parsed ? JobCron.NextUtc(parsed, zone, now) : null
            }, cancellationToken);
            await repository.AddChangeAsync(new JobScheduleChangeEntity
            {
                ChangedAt = now,
                JobKey = job.Key,
                Kind = JobScheduleChangeKind.Assigned,
                After = cron
            }, cancellationToken);
            assigned++;
            changed = true;
        }
        foreach (var schedule in schedules.Where(schedule => !schedule.IsRemoved && schedule.IsEnabled && schedule.NextRunAt is null))
        {
            schedule.NextRunAt = Next(schedule.Cron, zone, now);
            changed = true;
        }
        if (changed) await repository.SaveChangesAsync(cancellationToken);
        return assigned;
    }

    public async Task<JobClaim?> ClaimNextAsync(string owner, CancellationToken cancellationToken)
    {
        if (catalog.Keys.Count == 0) return null;
        var now = Now;
        var schedule = await repository.ClaimDueAsync(catalog.Keys, owner, now, now + Lease, cancellationToken);
        if (schedule is null) return null;
        var job = catalog.Find(schedule.JobKey)!;
        var runNow = schedule.RunNowRequestedAt is not null;
        var run = new JobRunEntity
        {
            JobKey = schedule.JobKey,
            Trigger = runNow ? JobRunTrigger.RunNow : JobRunTrigger.Schedule,
            TriggeredByUserId = runNow ? schedule.RunNowRequestedByUserId : null,
            StartedAt = now,
            MaxDurationMinutes = schedule.MaxDurationMinutes ?? job.Definition.DefaultMaxDurationMinutes,
            LeaseOwner = owner
        };
        // A run still shown as running lost its instance (its lease ran out before this claim).
        await repository.InterruptRunningAsync(schedule.JobKey, run.Id, now, cancellationToken);
        await repository.AddRunAsync(run, cancellationToken);
        schedule.CurrentRunId = run.Id;
        schedule.RunNowRequestedAt = null;
        schedule.RunNowRequestedByUserId = null;
        if (schedule.IsEnabled && (!runNow || schedule.NextRunAt is null || schedule.NextRunAt <= now))
        {
            var zone = JobCron.ZoneOrDefault((await repository.GetSettingsAsync(cancellationToken))?.TimeZone);
            schedule.NextRunAt = Next(schedule.Cron, zone, now);
        }
        await repository.SaveChangesAsync(cancellationToken);
        return new(schedule.Id, run.Id, job, run.Trigger, now);
    }

    public async Task<DateTime?> NextDueAsync(CancellationToken cancellationToken)
    {
        if (catalog.Keys.Count == 0) return null;
        var now = Now;
        DateTime? next = null;
        foreach (var schedule in await repository.ListSchedulesAsync(false, cancellationToken))
        {
            if (schedule.IsRemoved || catalog.Find(schedule.JobKey) is null) continue;
            DateTime? due = schedule.RunNowRequestedAt is not null ? now : schedule.IsEnabled ? schedule.NextRunAt : null;
            if (due is not { } at) continue;
            // A held job can be taken again only when its lease ends.
            if (schedule.LeaseExpiresAt is { } lease && lease > at) at = lease;
            if (next is null || at < next) next = at;
        }
        return next;
    }

    public Task<bool> RenewLeaseAsync(JobClaim claim, string owner, CancellationToken cancellationToken) =>
        repository.RenewLeaseAsync(claim.ScheduleId, owner, Now + Lease, cancellationToken);

    public async Task CompleteAsync(JobClaim claim, string owner, JobRunStatus status, JobRunResult? result, string? errorType,
        CancellationToken cancellationToken)
    {
        var now = Now;
        var run = await repository.GetRunAsync(claim.RunId, cancellationToken);
        if (run is not null)
        {
            run.Status = status;
            run.FinishedAt = now;
            run.IsOvertime = now - run.StartedAt > TimeSpan.FromMinutes(run.MaxDurationMinutes);
            run.Output = Truncate(result?.Output, JobRunEntity.MaxOutputLength);
            run.OutputKind = result?.OutputKind is { Length: > 0 and <= JobRunEntity.MaxOutputKindLength } kind ? kind : null;
            run.OutputCount = run.OutputKind is null ? null : result?.OutputCount;
            run.ErrorType = Truncate(errorType, JobRunEntity.MaxErrorTypeLength);
        }
        var schedule = await repository.GetScheduleAsync(claim.Job.Definition.Key, cancellationToken);
        // Only the holder releases the job; when the lease was lost, the instance that took over owns the schedule.
        if (schedule is not null && schedule.LeaseOwner == owner && schedule.CurrentRunId == claim.RunId)
        {
            schedule.LeaseOwner = null;
            schedule.LeaseExpiresAt = null;
            schedule.CurrentRunId = null;
            schedule.LastRunAt = claim.StartedAt;
            schedule.LastRunStatus = status;
            if (schedule.IsRemoved || !schedule.IsEnabled) schedule.NextRunAt = null;
            else if (schedule.NextRunAt is null || schedule.NextRunAt <= now)
            {
                var zone = JobCron.ZoneOrDefault((await repository.GetSettingsAsync(cancellationToken))?.TimeZone);
                schedule.NextRunAt = Next(schedule.Cron, zone, now);
            }
        }
        await repository.SaveChangesAsync(cancellationToken);
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private static DateTime? Next(string cron, TimeZoneInfo zone, DateTime now) =>
        JobCron.Parse(cron, zone, out _) is { } parsed ? JobCron.NextUtc(parsed, zone, now) : null;

    private static string? Truncate(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];
}
