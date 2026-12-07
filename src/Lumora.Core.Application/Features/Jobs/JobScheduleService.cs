using System.Globalization;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Jobs;

public interface IJobScheduleService
{
    Task<Result<JobListResponse>> ListAsync(CancellationToken cancellationToken);
    Task<Result<JobDetailResponse>> GetAsync(string jobKey, CancellationToken cancellationToken);
    /// <summary>Every declared job by feature, with whether it is assigned.</summary>
    Task<Result<IReadOnlyList<JobFeatureResponse>>> CatalogAsync(CancellationToken cancellationToken);
    /// <summary>Checks a cron and lists its next runs in the jobs' time zone.</summary>
    Task<Result<JobSchedulePreviewResponse>> PreviewAsync(PreviewJobScheduleRequest request, CancellationToken cancellationToken);
    Task<Result<JobResponse>> AssignAsync(AssignJobRequest request, CancellationToken cancellationToken);
    Task<Result<JobResponse>> UpdateAsync(string jobKey, SaveJobScheduleRequest request, CancellationToken cancellationToken);
    /// <summary>Stops the job and removes it from the list; a run in progress finishes.</summary>
    Task<Result> UnassignAsync(string jobKey, CancellationToken cancellationToken);
    /// <summary>Asks the scheduler to run the job at once (also when it is off).</summary>
    Task<Result<JobResponse>> RunNowAsync(string jobKey, CancellationToken cancellationToken);
    Task<Result<JobSettingsResponse>> GetSettingsAsync(CancellationToken cancellationToken);
    /// <summary>Changes the time zone every schedule is read in; next runs move with it.</summary>
    Task<Result<JobSettingsResponse>> UpdateSettingsAsync(UpdateJobSettingsRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The Job schedule page: which declared jobs are assigned, when they run, run now, un-assign and the time zone. Every
/// change is kept as a schedule change. Platform-wide; needs CAN_MANAGE_JOBS.
/// </summary>
public sealed class JobScheduleService(
    IJobScheduleRepository repository,
    JobCatalog catalog,
    ICurrentUser currentUser,
    IJobSchedulerSignal? signal = null,
    TimeProvider? clock = null) : IJobScheduleService
{
    public const int PreviewRunCount = 5;
    public const int RecentRunCount = 5;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public async Task<Result<JobListResponse>> ListAsync(CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobListResponse>.Failure(JobErrors.Forbidden);
        var zone = await ZoneAsync(cancellationToken);
        var schedules = (await repository.ListSchedulesAsync(false, cancellationToken))
            .Where(schedule => !schedule.IsRemoved && catalog.Find(schedule.JobKey) is not null).ToList();
        var runs = (await repository.ListRunsByIdAsync(schedules.Select(schedule => schedule.CurrentRunId).OfType<Guid>(),
            cancellationToken)).ToDictionary(run => run.Id);
        var people = await repository.PeopleAsync(JobViews.UserIds(
            schedules.Select(schedule => schedule.UpdatedByUserId), runs.Values.Select(run => run.TriggeredByUserId)), cancellationToken);
        var jobs = schedules
            .Select(schedule => JobViews.Job(schedule, catalog.Find(schedule.JobKey)!.Definition,
                schedule.CurrentRunId is Guid id ? runs.GetValueOrDefault(id) : null, people,
                catalog.DescriptionValues(schedule.JobKey)))
            .OrderBy(job => job.FeatureName, StringComparer.OrdinalIgnoreCase).ThenBy(job => job.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var assigned = schedules.Select(schedule => schedule.JobKey).ToHashSet(StringComparer.Ordinal);
        return Result<JobListResponse>.Success(new(zone.Id, jobs, catalog.Keys.Count(key => !assigned.Contains(key))));
    }

    public async Task<Result<JobDetailResponse>> GetAsync(string jobKey, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobDetailResponse>.Failure(JobErrors.Forbidden);
        var (schedule, job) = await AssignedAsync(jobKey, cancellationToken);
        if (schedule is null || job is null) return Result<JobDetailResponse>.Failure(JobErrors.NotFound);
        var recent = await repository.RecentRunsAsync(jobKey, RecentRunCount, cancellationToken);
        var current = schedule.CurrentRunId is Guid id
            ? recent.FirstOrDefault(run => run.Id == id) ?? await repository.GetRunAsync(id, cancellationToken)
            : null;
        var people = await repository.PeopleAsync(JobViews.UserIds(
            [schedule.UpdatedByUserId, current?.TriggeredByUserId], recent.Select(run => run.TriggeredByUserId)), cancellationToken);
        return Result<JobDetailResponse>.Success(new(JobViews.Job(schedule, job.Definition, current, people, catalog.DescriptionValues(job.Definition.Key)),
            recent.Select(run => JobViews.Run(run, people)).ToList()));
    }

    public async Task<Result<IReadOnlyList<JobFeatureResponse>>> CatalogAsync(CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<IReadOnlyList<JobFeatureResponse>>.Failure(JobErrors.Forbidden);
        var assigned = (await repository.ListSchedulesAsync(false, cancellationToken))
            .Where(schedule => !schedule.IsRemoved).Select(schedule => schedule.JobKey).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<JobFeatureResponse> features = catalog.Jobs
            .GroupBy(job => job.Definition.FeatureKey, StringComparer.Ordinal)
            .Select(group => new JobFeatureResponse(group.Key, group.First().Definition.FeatureName, group
                .Select(job => new JobDefinitionResponse(job.Definition.Key, job.Definition.Name, job.Definition.Description,
                    job.Definition.DefaultCron, job.Definition.DefaultMaxDurationMinutes, assigned.Contains(job.Definition.Key),
                    catalog.DescriptionValues(job.Definition.Key)))
                .ToList()))
            .OrderBy(feature => feature.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Result<IReadOnlyList<JobFeatureResponse>>.Success(features);
    }

    public async Task<Result<JobSchedulePreviewResponse>> PreviewAsync(PreviewJobScheduleRequest request,
        CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobSchedulePreviewResponse>.Failure(JobErrors.Forbidden);
        var zone = await ZoneAsync(cancellationToken);
        var cron = JobCron.Normalize(request.Cron);
        var schedule = JobCron.TryParse(cron, zone, out AppError? problem);
        return Result<JobSchedulePreviewResponse>.Success(schedule is null
            ? new(cron, false, problem?.Message, [], problem?.Code, problem?.Values)
            : new(cron, true, null, JobCron.NextRunsUtc(schedule, zone, Now, PreviewRunCount)));
    }

    public async Task<Result<JobResponse>> AssignAsync(AssignJobRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobResponse>.Failure(JobErrors.Forbidden);
        var job = catalog.Find(request.JobKey);
        if (job is null) return Result<JobResponse>.Failure(JobErrors.UnknownJob);
        var zone = await ZoneAsync(cancellationToken);
        var cron = JobCron.Normalize(string.IsNullOrWhiteSpace(request.Cron) ? job.Definition.DefaultCron : request.Cron);
        var problem = Validate(cron, request.MaxDurationMinutes, zone, out var parsed);
        if (problem is not null) return Result<JobResponse>.Failure(problem);

        var schedule = await repository.GetScheduleAsync(job.Definition.Key, cancellationToken);
        if (schedule is { IsRemoved: false }) return Result<JobResponse>.Failure(JobErrors.AlreadyAssigned);
        var isNew = schedule is null;
        schedule ??= new JobScheduleEntity { JobKey = job.Definition.Key, CreatedAt = Now };
        schedule.Cron = cron;
        schedule.IsEnabled = request.IsEnabled;
        schedule.MaxDurationMinutes = request.MaxDurationMinutes;
        schedule.IsRemoved = false;
        schedule.RunNowRequestedAt = null;
        schedule.RunNowRequestedByUserId = null;
        schedule.NextRunAt = request.IsEnabled ? JobCron.NextUtc(parsed!, zone, Now) : null;
        Touch(schedule);
        if (isNew) await repository.AddScheduleAsync(schedule, cancellationToken);
        await AddChangeAsync(job.Definition.Key, JobScheduleChangeKind.Assigned, null,
            request.IsEnabled ? cron : cron + JobScheduleChangeEntity.OffSuffix, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);
        signal?.Notify();
        return Result<JobResponse>.Success(await ViewAsync(schedule, job, cancellationToken));
    }

    public async Task<Result<JobResponse>> UpdateAsync(string jobKey, SaveJobScheduleRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobResponse>.Failure(JobErrors.Forbidden);
        var (schedule, job) = await AssignedAsync(jobKey, cancellationToken);
        if (schedule is null || job is null) return Result<JobResponse>.Failure(JobErrors.NotFound);
        var zone = await ZoneAsync(cancellationToken);
        var cron = JobCron.Normalize(request.Cron);
        var problem = Validate(cron, request.MaxDurationMinutes, zone, out var parsed);
        if (problem is not null) return Result<JobResponse>.Failure(problem);

        var cronChanged = !string.Equals(schedule.Cron, cron, StringComparison.Ordinal);
        var enabledChanged = schedule.IsEnabled != request.IsEnabled;
        var maxChanged = schedule.MaxDurationMinutes != request.MaxDurationMinutes;
        if (!cronChanged && !enabledChanged && !maxChanged)
            return Result<JobResponse>.Success(await ViewAsync(schedule, job, cancellationToken));

        if (cronChanged) await AddChangeAsync(jobKey, JobScheduleChangeKind.ScheduleChanged, schedule.Cron, cron, cancellationToken);
        if (enabledChanged)
            await AddChangeAsync(jobKey, request.IsEnabled ? JobScheduleChangeKind.TurnedOn : JobScheduleChangeKind.TurnedOff, null, null,
                cancellationToken);
        if (maxChanged)
            await AddChangeAsync(jobKey, JobScheduleChangeKind.MaxDurationChanged, Minutes(schedule.MaxDurationMinutes),
                Minutes(request.MaxDurationMinutes), cancellationToken);
        schedule.Cron = cron;
        schedule.IsEnabled = request.IsEnabled;
        schedule.MaxDurationMinutes = request.MaxDurationMinutes;
        if (cronChanged || enabledChanged) schedule.NextRunAt = request.IsEnabled ? JobCron.NextUtc(parsed!, zone, Now) : null;
        Touch(schedule);
        await repository.SaveChangesAsync(cancellationToken);
        signal?.Notify();
        return Result<JobResponse>.Success(await ViewAsync(schedule, job, cancellationToken));
    }

    public async Task<Result> UnassignAsync(string jobKey, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result.Failure(JobErrors.Forbidden);
        var (schedule, _) = await AssignedAsync(jobKey, cancellationToken);
        if (schedule is null) return Result.Failure(JobErrors.NotFound);
        schedule.IsRemoved = true;
        schedule.NextRunAt = null;
        schedule.RunNowRequestedAt = null;
        schedule.RunNowRequestedByUserId = null;
        Touch(schedule);
        await AddChangeAsync(jobKey, JobScheduleChangeKind.Unassigned, schedule.Cron, null, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<JobResponse>> RunNowAsync(string jobKey, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobResponse>.Failure(JobErrors.Forbidden);
        var (schedule, job) = await AssignedAsync(jobKey, cancellationToken);
        if (schedule is null || job is null) return Result<JobResponse>.Failure(JobErrors.NotFound);
        if (schedule.CurrentRunId is not null && schedule.LeaseExpiresAt > Now) return Result<JobResponse>.Failure(JobErrors.AlreadyRunning);
        // Asking twice before the scheduler picks it up starts one run.
        if (schedule.RunNowRequestedAt is null)
        {
            schedule.RunNowRequestedAt = Now;
            schedule.RunNowRequestedByUserId = currentUser.UserId;
            await repository.SaveChangesAsync(cancellationToken);
        }
        signal?.Notify();
        return Result<JobResponse>.Success(await ViewAsync(schedule, job, cancellationToken));
    }

    public async Task<Result<JobSettingsResponse>> GetSettingsAsync(CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobSettingsResponse>.Failure(JobErrors.Forbidden);
        return Result<JobSettingsResponse>.Success(await SettingsViewAsync(await repository.GetSettingsAsync(cancellationToken),
            cancellationToken));
    }

    public async Task<Result<JobSettingsResponse>> UpdateSettingsAsync(UpdateJobSettingsRequest request, CancellationToken cancellationToken)
    {
        if (!CanManage) return Result<JobSettingsResponse>.Failure(JobErrors.Forbidden);
        var zone = JobCron.FindTimeZone(request.TimeZone?.Trim());
        if (zone is null) return Result<JobSettingsResponse>.Failure(JobErrors.InvalidTimeZone);
        var id = request.TimeZone!.Trim();
        var settings = await repository.GetSettingsAsync(cancellationToken);
        var before = settings?.TimeZone ?? JobSettingsEntity.DefaultTimeZone;
        if (string.Equals(before, id, StringComparison.Ordinal))
            return Result<JobSettingsResponse>.Success(await SettingsViewAsync(settings, cancellationToken));

        if (settings is null)
        {
            settings = new JobSettingsEntity();
            await repository.AddSettingsAsync(settings, cancellationToken);
        }
        settings.TimeZone = id;
        settings.UpdatedAt = Now;
        settings.UpdatedByUserId = currentUser.UserId;
        // Every schedule now reads its cron in the new zone.
        foreach (var schedule in await repository.ListSchedulesAsync(true, cancellationToken))
        {
            if (schedule.IsRemoved || !schedule.IsEnabled) continue;
            schedule.NextRunAt = JobCron.Parse(schedule.Cron, zone, out _) is { } parsed ? JobCron.NextUtc(parsed, zone, Now) : null;
        }
        await AddChangeAsync(null, JobScheduleChangeKind.TimeZoneChanged, before, id, cancellationToken);
        await repository.SaveChangesAsync(cancellationToken);
        signal?.Notify();
        return Result<JobSettingsResponse>.Success(await SettingsViewAsync(settings, cancellationToken));
    }

    private bool CanManage => currentUser.Permissions.Contains(Permissions.Jobs.Manage, StringComparer.Ordinal);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    private async Task<TimeZoneInfo> ZoneAsync(CancellationToken cancellationToken) =>
        JobCron.ZoneOrDefault((await repository.GetSettingsAsync(cancellationToken))?.TimeZone);

    private async Task<(JobScheduleEntity? Schedule, JobRegistration? Job)> AssignedAsync(string jobKey, CancellationToken cancellationToken)
    {
        var job = catalog.Find(jobKey);
        if (job is null) return (null, null);
        var schedule = await repository.GetScheduleAsync(jobKey, cancellationToken);
        return schedule is { IsRemoved: false } ? (schedule, job) : (null, null);
    }

    private static AppError? Validate(string cron, int? maxDurationMinutes, TimeZoneInfo zone, out CronSchedule? parsed)
    {
        parsed = null;
        if (cron.Length > JobScheduleEntity.MaxCronLength) return JobErrors.InvalidCron(null);
        parsed = JobCron.TryParse(cron, zone, out AppError? problem);
        if (parsed is null) return problem;
        if (maxDurationMinutes is < JobScheduleEntity.MinMaxDurationMinutes or > JobScheduleEntity.MaxMaxDurationMinutes)
            return JobErrors.InvalidMaxDuration;
        return null;
    }

    private void Touch(JobScheduleEntity schedule)
    {
        schedule.UpdatedAt = Now;
        schedule.UpdatedByUserId = currentUser.UserId;
    }

    private Task AddChangeAsync(string? jobKey, JobScheduleChangeKind kind, string? before, string? after,
        CancellationToken cancellationToken) =>
        repository.AddChangeAsync(new JobScheduleChangeEntity
        {
            ChangedAt = Now,
            UserId = currentUser.UserId,
            JobKey = jobKey,
            Kind = kind,
            Before = Truncate(before),
            After = Truncate(after)
        }, cancellationToken);

    private async Task<JobResponse> ViewAsync(JobScheduleEntity schedule, JobRegistration job, CancellationToken cancellationToken)
    {
        var current = schedule.CurrentRunId is Guid id ? await repository.GetRunAsync(id, cancellationToken) : null;
        var people = await repository.PeopleAsync(JobViews.UserIds([schedule.UpdatedByUserId, current?.TriggeredByUserId]),
            cancellationToken);
        return JobViews.Job(schedule, job.Definition, current, people, catalog.DescriptionValues(job.Definition.Key));
    }

    private async Task<JobSettingsResponse> SettingsViewAsync(JobSettingsEntity? settings, CancellationToken cancellationToken)
    {
        if (settings is null) return new(JobCron.ZoneOrDefault(null).Id, null, null);
        var people = await repository.PeopleAsync(JobViews.UserIds([settings.UpdatedByUserId]), cancellationToken);
        return new(settings.TimeZone, settings.UpdatedAt, JobViews.Person(settings.UpdatedByUserId, people));
    }

    private static string? Minutes(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static string? Truncate(string? value) =>
        value is null || value.Length <= JobScheduleChangeEntity.MaxValueLength ? value : value[..JobScheduleChangeEntity.MaxValueLength];
}
