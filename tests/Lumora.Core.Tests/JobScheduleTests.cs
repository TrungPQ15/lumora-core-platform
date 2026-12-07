using System.Reflection;
using Lumora.Core.Application.Features.Jobs;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Infrastructure.Repositories;
using Xunit;

namespace Lumora.Core.Tests;

public sealed class JobScheduleTests
{
    private static readonly JobDefinition Sync = new("bikes.sync-stations", "bikes", "Bike rental", "Sync stations",
        "Copies station data.", "*/15 * * * *", 10);
    private static readonly JobDefinition Report = new("bikes.daily-report", "bikes", "Bike rental", "Daily report",
        "Sends the daily report.", "0 9 * * *", 30, AssignByDefault: false);

    [Fact]
    public void Cron_is_read_in_the_time_zone_and_skips_or_merges_clock_changes()
    {
        var saigon = JobCron.ZoneOrDefault("Asia/Ho_Chi_Minh");
        var daily = JobCron.Parse("0 9 * * *", saigon, out _)!;
        Assert.Equal(Utc(2026, 11, 20, 2, 0), JobCron.NextUtc(daily, saigon, Utc(2026, 11, 20, 0, 0)));
        Assert.Equal(Utc(2026, 11, 21, 2, 0), JobCron.NextUtc(daily, saigon, Utc(2026, 11, 20, 2, 0)));

        var newYork = JobCron.FindTimeZone("America/New_York")!;
        var early = JobCron.Parse("30 2 * * *", newYork, out _)!;
        // 02:30 does not exist on 8 March 2026 (clocks jump to 03:00): the next run is the day after, in summer time.
        Assert.Equal(Utc(2026, 3, 9, 6, 30), JobCron.NextUtc(early, newYork, Utc(2026, 3, 8, 5, 0)));
        // 01:30 happens twice on 1 November 2026: the job runs once.
        var repeated = JobCron.Parse("30 1 * * *", newYork, out _)!;
        var runs = JobCron.NextRunsUtc(repeated, newYork, Utc(2026, 11, 1, 4, 0), 2);
        Assert.Equal(runs[0].Date.AddDays(1), runs[1].Date);

        Assert.Null(JobCron.Parse("* * * * *", saigon, out var tooOften));
        Assert.Contains("5 minutes", tooOften);
        Assert.Null(JobCron.Parse("0 9 * *", saigon, out var short_));
        Assert.Contains("Asia/Ho_Chi_Minh", short_);
        Assert.Equal("0 9 * * 1-5", JobCron.Normalize("  0  9 * *   1-5 "));
    }

    [Fact]
    public async Task The_next_due_time_is_the_earliest_run_now_at_once_and_a_held_job_after_its_lease()
    {
        using var fixture = new Fixture();
        Assert.Null(await fixture.Runner.NextDueAsync(default));
        await fixture.Runner.AssignDefaultsAsync(default);
        var start = fixture.Clock.GetUtcNow().UtcDateTime;
        Assert.Equal(start.AddMinutes(15), await fixture.Runner.NextDueAsync(default));

        await fixture.Schedules.RunNowAsync(Sync.Key, default);
        Assert.Equal(start, await fixture.Runner.NextDueAsync(default));

        var claim = await fixture.Runner.ClaimNextAsync("instance-a", default);
        Assert.NotNull(claim);
        Assert.Equal(start.AddMinutes(15), await fixture.Runner.NextDueAsync(default));
        // Due again while this run still holds it: due when the lease ends.
        var schedule = (await fixture.Repository.GetScheduleAsync(Sync.Key, default))!;
        schedule.NextRunAt = start;
        await fixture.Repository.SaveChangesAsync(default);
        Assert.Equal(start + JobRunner.Lease, await fixture.Runner.NextDueAsync(default));
    }

    [Fact]
    public void The_catalog_refuses_duplicate_keys_and_invalid_defaults()
    {
        Assert.Throws<InvalidOperationException>(() => new JobCatalog([new(Sync, typeof(OkJob)), new(Sync, typeof(OkJob))]));
        Assert.Throws<InvalidOperationException>(() => new JobCatalog([new(Sync with { DefaultCron = "nope" }, typeof(OkJob))]));
        Assert.Throws<InvalidOperationException>(() => new JobCatalog([new(Sync with { DefaultMaxDurationMinutes = 1 }, typeof(OkJob))]));
    }

    [Fact]
    public async Task Jobs_are_assigned_by_default_once_and_un_assigning_survives_a_restart()
    {
        using var fixture = new Fixture();
        Assert.Equal(1, await fixture.Runner.AssignDefaultsAsync(default));
        Assert.Equal(0, await fixture.Runner.AssignDefaultsAsync(default));

        var list = (await fixture.Schedules.ListAsync(default)).Value!;
        var job = Assert.Single(list.Jobs);
        Assert.Equal(Sync.Key, job.Key);
        Assert.Equal("*/15 * * * *", job.Cron);
        Assert.Equal(Utc(2026, 11, 20, 1, 15), job.NextRunAt);
        Assert.Null(job.UpdatedBy);
        Assert.Equal(1, list.UnassignedCount);
        Assert.Equal("Asia/Ho_Chi_Minh", list.TimeZone);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await fixture.Schedules.UnassignAsync(Sync.Key, default)).IsSuccess);
        Assert.Equal(0, await fixture.Runner.AssignDefaultsAsync(default));
        Assert.Empty((await fixture.Schedules.ListAsync(default)).Value!.Jobs);
        Assert.Null(await fixture.Runner.ClaimNextAsync("a", default));

        var catalog = (await fixture.Schedules.CatalogAsync(default)).Value!;
        Assert.All(Assert.Single(catalog).Jobs, item => Assert.False(item.IsAssigned));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var assigned = await fixture.Schedules.AssignAsync(new(Sync.Key, "0 6 * * *", false, 20), default);
        Assert.True(assigned.IsSuccess);
        Assert.False(assigned.Value!.IsEnabled);
        Assert.Null(assigned.Value.NextRunAt);
        Assert.Equal(fixture.UserId, assigned.Value.UpdatedBy?.UserId);
        Assert.Equal(JobErrors.AlreadyAssigned, (await fixture.Schedules.AssignAsync(new(Sync.Key, null, true, null), default)).Error);
        Assert.Equal(JobErrors.UnknownJob, (await fixture.Schedules.AssignAsync(new("missing", null, true, null), default)).Error);

        var changes = (await fixture.History.ListChangesAsync(new(), 1, 25, default)).Value!.Data;
        Assert.Equal([JobScheduleChangeKind.Assigned, JobScheduleChangeKind.Unassigned, JobScheduleChangeKind.Assigned],
            changes.Select(change => change.Kind).ToArray());
        Assert.Equal("0 6 * * *" + JobScheduleChangeEntity.OffSuffix, changes[0].After);
        Assert.Equal(fixture.UserEmail, changes[0].ChangedBy?.Email);
        Assert.Null(changes[2].ChangedBy);
    }

    [Fact]
    public async Task Editing_records_each_change_and_refuses_invalid_schedules()
    {
        using var fixture = new Fixture();
        await fixture.Runner.AssignDefaultsAsync(default);

        var invalid = await fixture.Schedules.UpdateAsync(Sync.Key, new("*/2 * * * *", true, null), default);
        Assert.Equal("CRON_TOO_FREQUENT", invalid.Error?.Code);
        Assert.Equal("5", invalid.Error?.Values?["minutes"]);
        Assert.Equal(JobErrors.InvalidMaxDuration,
            (await fixture.Schedules.UpdateAsync(Sync.Key, new("*/15 * * * *", true, 721), default)).Error);
        Assert.Equal(JobErrors.NotFound, (await fixture.Schedules.UpdateAsync(Report.Key, new("0 9 * * *", true, null), default)).Error);

        var unchanged = await fixture.Schedules.UpdateAsync(Sync.Key, new("*/15  * * * *", true, null), default);
        Assert.True(unchanged.IsSuccess);
        Assert.Equal(1, (await fixture.History.CountsAsync(new(), default)).Value!.Changes);

        var updated = (await fixture.Schedules.UpdateAsync(Sync.Key, new("0 7 * * 1-5", false, 45), default)).Value!;
        Assert.Equal("0 7 * * 1-5", updated.Cron);
        Assert.Null(updated.NextRunAt);
        Assert.Equal(45, updated.MaxDurationMinutes);
        var kinds = (await fixture.History.ListChangesAsync(new(JobKey: Sync.Key), 1, 25, default)).Value!.Data.Select(change => change.Kind);
        Assert.Contains(JobScheduleChangeKind.ScheduleChanged, kinds);
        Assert.Contains(JobScheduleChangeKind.TurnedOff, kinds);
        Assert.Contains(JobScheduleChangeKind.MaxDurationChanged, kinds);

        var back = (await fixture.Schedules.UpdateAsync(Sync.Key, new("0 7 * * 1-5", true, 45), default)).Value!;
        // Friday 20 November 2026, 08:00 in Saigon: the next weekday 07:00 is Monday 23rd (00:00 UTC).
        Assert.Equal(Utc(2026, 11, 23, 0, 0), back.NextRunAt);

        var preview = (await fixture.Schedules.PreviewAsync(new("0 */6 * * *"), default)).Value!;
        Assert.True(preview.IsValid);
        Assert.Equal(5, preview.NextRuns.Count);
        Assert.Equal(Utc(2026, 11, 20, 5, 0), preview.NextRuns[0]);
        Assert.False((await fixture.Schedules.PreviewAsync(new("bad"), default)).Value!.IsValid);
    }

    [Fact]
    public async Task Run_now_starts_an_off_job_once_and_records_who_asked()
    {
        using var fixture = new Fixture();
        await fixture.Runner.AssignDefaultsAsync(default);
        await fixture.Schedules.UpdateAsync(Sync.Key, new("*/15 * * * *", false, null), default);
        Assert.Null(await fixture.Runner.ClaimNextAsync("a", default));

        Assert.True((await fixture.Schedules.RunNowAsync(Sync.Key, default)).Value!.RunNowPending);
        Assert.True((await fixture.Schedules.RunNowAsync(Sync.Key, default)).IsSuccess);
        var claim = await fixture.Runner.ClaimNextAsync("a", default);
        Assert.NotNull(claim);
        Assert.Equal(JobRunTrigger.RunNow, claim!.Trigger);
        Assert.Null(await fixture.Runner.ClaimNextAsync("b", default));
        Assert.Equal(JobErrors.AlreadyRunning, (await fixture.Schedules.RunNowAsync(Sync.Key, default)).Error);
        var running = (await fixture.Schedules.ListAsync(default)).Value!.Jobs.Single();
        Assert.Equal(claim.RunId, running.CurrentRun?.Id);

        fixture.Clock.Advance(TimeSpan.FromSeconds(3));
        await fixture.Runner.CompleteAsync(claim, "a", JobRunStatus.Succeeded, new JobRunResult("Copied 12"), null, default);
        var detail = (await fixture.Schedules.GetAsync(Sync.Key, default)).Value!;
        Assert.Null(detail.Job.CurrentRun);
        Assert.Equal(JobRunStatus.Succeeded, detail.Job.LastRunStatus);
        Assert.Null(detail.Job.NextRunAt);
        var run = Assert.Single(detail.RecentRuns);
        Assert.Equal("Copied 12", run.Output);
        Assert.Equal(3000, run.DurationMs);
        Assert.Equal(fixture.UserId, run.TriggeredBy?.UserId);
    }

    [Fact]
    public async Task Due_jobs_run_once_per_lease_and_a_lost_instance_is_marked_interrupted()
    {
        using var fixture = new Fixture();
        await fixture.Runner.AssignDefaultsAsync(default);
        Assert.Null(await fixture.Runner.ClaimNextAsync("a", default));

        fixture.Clock.Advance(TimeSpan.FromMinutes(15));
        var first = await fixture.Runner.ClaimNextAsync("a", default);
        Assert.Equal(JobRunTrigger.Schedule, first!.Trigger);
        Assert.Equal(Utc(2026, 11, 20, 1, 30), (await fixture.Schedules.ListAsync(default)).Value!.Jobs.Single().NextRunAt);

        // Instance "a" stops; once its lease and the next run time pass, "b" takes the job and closes the lost run.
        fixture.Clock.Advance(TimeSpan.FromMinutes(16));
        fixture.Clock.Advance(JobRunner.Lease + TimeSpan.FromMinutes(1));
        var second = await fixture.Runner.ClaimNextAsync("b", default);
        Assert.NotNull(second);
        Assert.False(await fixture.Runner.RenewLeaseAsync(first, "a", default));
        var runs = (await fixture.History.ListRunsAsync(new(), 1, 25, default)).Value!.Data;
        Assert.Equal(JobRunStatus.Interrupted, runs.Single(run => run.Id == first.RunId).Status);

        // A run longer than its maximum duration (10 minutes) is Overtime.
        fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        await fixture.Runner.CompleteAsync(second!, "b", JobRunStatus.Succeeded, null, null, default);
        var overtime = (await fixture.History.ListRunsAsync(new(Result: JobRunResultFilter.Overtime), 1, 25, default)).Value!.Data;
        Assert.Equal(second!.RunId, Assert.Single(overtime).Id);
    }

    [Fact]
    public async Task Changing_the_time_zone_moves_next_runs_and_is_recorded()
    {
        using var fixture = new Fixture();
        await fixture.Runner.AssignDefaultsAsync(default);
        await fixture.Schedules.UpdateAsync(Sync.Key, new("0 9 * * *", true, null), default);
        Assert.Equal(Utc(2026, 11, 20, 2, 0), (await fixture.Schedules.ListAsync(default)).Value!.Jobs.Single().NextRunAt);

        Assert.Equal(JobErrors.InvalidTimeZone, (await fixture.Schedules.UpdateSettingsAsync(new("Mars/Base"), default)).Error);
        var settings = (await fixture.Schedules.UpdateSettingsAsync(new("Asia/Tokyo"), default)).Value!;
        Assert.Equal("Asia/Tokyo", settings.TimeZone);
        Assert.Equal(fixture.UserId, settings.UpdatedBy?.UserId);
        // 09:00 in Tokyo is 00:00 UTC; it is 01:00 UTC now, so the next one is tomorrow.
        Assert.Equal(Utc(2026, 11, 21, 0, 0), (await fixture.Schedules.ListAsync(default)).Value!.Jobs.Single().NextRunAt);

        var change = (await fixture.History.ListChangesAsync(new(Kind: JobScheduleChangeKind.TimeZoneChanged), 1, 25, default)).Value!.Data.Single();
        Assert.Null(change.JobKey);
        Assert.Equal(("Asia/Ho_Chi_Minh", "Asia/Tokyo"), (change.Before, change.After));
        // A job filter leaves out changes that apply to every job.
        Assert.DoesNotContain((await fixture.History.ListChangesAsync(new(Search: "sync"), 1, 25, default)).Value!.Data,
            item => item.Kind == JobScheduleChangeKind.TimeZoneChanged);
    }

    [Fact]
    public async Task History_filters_counts_and_exports_csv()
    {
        using var fixture = new Fixture();
        await fixture.Runner.AssignDefaultsAsync(default);
        await fixture.Schedules.AssignAsync(new(Report.Key, null, true, null), default);
        await fixture.Schedules.RunNowAsync(Report.Key, default);
        var report = await fixture.Runner.ClaimNextAsync("a", default);
        await fixture.Runner.CompleteAsync(report!, "a", JobRunStatus.Failed, null, "TimeoutException", default);
        fixture.Clock.Advance(TimeSpan.FromMinutes(15));
        var sync = await fixture.Runner.ClaimNextAsync("a", default);
        await fixture.Runner.CompleteAsync(sync!, "a", JobRunStatus.Succeeded, new JobRunResult("=1+1"), null, default);

        Assert.Equal(2, (await fixture.History.ListRunsAsync(new(), 1, 25, default)).Value!.TotalItems);
        Assert.Equal(Report.Key, (await fixture.History.ListRunsAsync(new(Result: JobRunResultFilter.Failed), 1, 25, default)).Value!.Data.Single().JobKey);
        Assert.Equal(Report.Key, (await fixture.History.ListRunsAsync(new(Trigger: JobRunTrigger.RunNow), 1, 25, default)).Value!.Data.Single().JobKey);
        Assert.Equal(Sync.Key, (await fixture.History.ListRunsAsync(new(Search: "STATIONS"), 1, 25, default)).Value!.Data.Single().JobKey);
        Assert.Empty((await fixture.History.ListRunsAsync(new(FeatureKey: "other"), 1, 25, default)).Value!.Data);
        Assert.Equal(Report.Key, (await fixture.History.ListRunsAsync(new(JobKeys: [Report.Key]), 1, 25, default)).Value!.Data.Single().JobKey);
        Assert.Empty((await fixture.History.ListRunsAsync(new(Search: "report", JobKeys: [Sync.Key]), 1, 25, default)).Value!.Data);
        var counts = (await fixture.History.CountsAsync(new(Result: JobRunResultFilter.Failed), default)).Value!;
        Assert.Equal((2, 2), (counts.Runs, counts.Changes));
        Assert.Equal(JobErrors.InvalidRange,
            (await fixture.History.ListRunsAsync(new(From: Utc(2026, 11, 21, 0, 0), To: Utc(2026, 11, 20, 0, 0)), 1, 25, default)).Error);

        var csv = (await fixture.History.ExportRunsAsync(new(), default)).Value!;
        var lines = csv.TrimEnd().Split(Environment.NewLine);
        Assert.StartsWith("Started (Asia/Ho_Chi_Minh),Feature,Job,Trigger", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Contains("'=1+1", csv);
        Assert.Contains($"Run now,{fixture.UserEmail},Failed", csv);
        var changes = (await fixture.History.ExportChangesAsync(new(), default)).Value!;
        Assert.Contains("Lumora,Bike rental,Sync stations,Assigned,,*/15 * * * *", changes);
    }

    [Fact]
    public async Task Only_job_managers_reach_the_schedule()
    {
        using var fixture = new Fixture(permissions: []);
        Assert.Equal(JobErrors.Forbidden, (await fixture.Schedules.ListAsync(default)).Error);
        Assert.Equal(JobErrors.Forbidden, (await fixture.Schedules.RunNowAsync(Sync.Key, default)).Error);
        Assert.Equal(JobErrors.Forbidden, (await fixture.History.ListRunsAsync(new(), 1, 25, default)).Error);
    }

    [Fact]
    public async Task The_history_clean_up_deletes_only_old_finished_runs()
    {
        using var fixture = new Fixture();
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        fixture.Db.AddRange(
            new JobRunEntity { JobKey = Sync.Key, Status = JobRunStatus.Succeeded, StartedAt = now.AddDays(-91), MaxDurationMinutes = 10 },
            new JobRunEntity { JobKey = Sync.Key, Status = JobRunStatus.Running, StartedAt = now.AddDays(-91), MaxDurationMinutes = 10 },
            new JobRunEntity { JobKey = Sync.Key, Status = JobRunStatus.Failed, StartedAt = now.AddDays(-89), MaxDurationMinutes = 10 });
        await fixture.Db.SaveChangesAsync();
        var result = await new PurgeJobHistoryJob(fixture.Repository, fixture.Clock)
            .RunAsync(new(Guid.NewGuid(), CoreJobs.PurgeJobHistory.Key, JobRunTrigger.Schedule, now), default);
        Assert.Equal("Deleted 1", result.Output);
        Assert.Equal(JobOutputs.Deleted, result.OutputKind);
        Assert.Equal(1, result.OutputCount);
        Assert.Equal(2, fixture.Db.Set<JobRunEntity>().Count());
    }

    private static DateTime Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed class OkJob : ILumoraJob
    {
        public Task<JobRunResult> RunAsync(JobRunContext context, CancellationToken cancellationToken) => Task.FromResult(JobRunResult.Done);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class Fixture : IDisposable
    {
        public CoreTestDbContext Db { get; } = InMemoryAppDb.Create();
        // Friday 20 November 2026, 01:00 UTC (08:00 in Saigon).
        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 11, 20, 1, 0, 0, TimeSpan.Zero));
        public Guid UserId { get; } = Guid.NewGuid();
        public string UserEmail => "admin@bikerental.example.test";
        public JobScheduleRepository Repository { get; }
        public JobScheduleService Schedules { get; }
        public JobHistoryService History { get; }
        public JobRunner Runner { get; }

        public Fixture(string[]? permissions = null)
        {
            Db.Add(new UserEntity { Id = UserId, Email = UserEmail, FirstName = "Ana", LastName = "Rider" });
            Db.SaveChanges();
            var catalog = new JobCatalog([new(Sync, typeof(OkJob)), new(Report, typeof(OkJob))]);
            var granted = permissions ?? [Permissions.Jobs.Manage];
            var user = Stub<ICurrentUser>((method, _) => method.Name switch
            {
                "get_Permissions" => granted,
                "get_UserId" => UserId,
                _ => null
            });
            Repository = new JobScheduleRepository(Db);
            Schedules = new JobScheduleService(Repository, catalog, user, null, Clock);
            History = new JobHistoryService(Repository, catalog, user);
            Runner = new JobRunner(Repository, catalog, Clock);
        }

        public void Dispose() => Db.Dispose();
    }

    private static T Stub<T>(Func<MethodInfo, object?[]?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, Handler>();
        ((Handler)(object)proxy).InvokeHandler = handler;
        return proxy;
    }

    public class Handler : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> InvokeHandler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => InvokeHandler(method!, args);
    }
}
