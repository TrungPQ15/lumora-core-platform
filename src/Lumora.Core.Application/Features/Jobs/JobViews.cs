using Lumora.Core.Application.Features.Branding;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Jobs;

/// <summary>Maps schedules, runs and people to responses (shared by the schedule and history services).</summary>
internal static class JobViews
{
    public static JobPersonResponse? Person(Guid? userId, IReadOnlyDictionary<Guid, JobPerson> people) =>
        userId is Guid id && people.TryGetValue(id, out var person)
            ? new(person.UserId, string.IsNullOrWhiteSpace(person.FullName) ? person.Email : person.FullName, person.Email,
                BrandingImages.UserAvatarUrl(person.UserId, person.AvatarBlobName))
            : null;

    public static long? DurationMs(JobRunEntity run) =>
        run.FinishedAt is { } finished ? (long)Math.Max(0, (finished - run.StartedAt).TotalMilliseconds) : null;

    public static JobRunResponse Run(JobRunEntity run, IReadOnlyDictionary<Guid, JobPerson> people) =>
        new(run.Id, run.JobKey, run.Trigger, Person(run.TriggeredByUserId, people), run.Status, run.IsOvertime, run.StartedAt,
            run.FinishedAt, DurationMs(run), run.MaxDurationMinutes, run.Output, run.ErrorType, run.OutputKind, run.OutputCount);

    public static JobResponse Job(JobScheduleEntity schedule, JobDefinition definition, JobRunEntity? currentRun,
        IReadOnlyDictionary<Guid, JobPerson> people, IReadOnlyDictionary<string, string>? descriptionValues = null) =>
        new(definition.Key, definition.Name, definition.Description, definition.FeatureKey, definition.FeatureName,
            schedule.Cron, schedule.IsEnabled, schedule.MaxDurationMinutes, definition.DefaultMaxDurationMinutes,
            definition.DefaultCron, schedule.IsEnabled ? schedule.NextRunAt : null, schedule.RunNowRequestedAt is not null,
            currentRun is { Status: JobRunStatus.Running } ? Run(currentRun, people) : null, schedule.LastRunAt,
            schedule.LastRunStatus, schedule.UpdatedAt, Person(schedule.UpdatedByUserId, people), descriptionValues);

    public static IEnumerable<Guid> UserIds(params IEnumerable<Guid?>[] lists) =>
        lists.SelectMany(list => list).OfType<Guid>().Distinct();
}
