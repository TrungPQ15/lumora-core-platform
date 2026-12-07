using System.Globalization;
using System.Text;
using Lumora.Core.Application.Common;
using Lumora.Core.Application.DTOs;
using Lumora.Core.Application.Features.EmailSettings;
using Lumora.Core.Application.Interfaces;
using Lumora.Core.Domain.Constants;
using Lumora.Core.Domain.Entities;
using Lumora.Core.Domain.Interfaces;

namespace Lumora.Core.Application.Features.Jobs;

public interface IJobHistoryService
{
    Task<Result<PagedResult<JobRunHistoryResponse>>> ListRunsAsync(JobHistoryFilter filter, int page, int pageSize,
        CancellationToken cancellationToken);
    Task<Result<PagedResult<JobChangeHistoryResponse>>> ListChangesAsync(JobHistoryFilter filter, int page, int pageSize,
        CancellationToken cancellationToken);
    /// <summary>How many runs and schedule changes match the shared filters (search, feature, job, dates).</summary>
    Task<Result<JobHistoryCountsResponse>> CountsAsync(JobHistoryFilter filter, CancellationToken cancellationToken);
    Task<Result<string>> ExportRunsAsync(JobHistoryFilter filter, CancellationToken cancellationToken);
    Task<Result<string>> ExportChangesAsync(JobHistoryFilter filter, CancellationToken cancellationToken);
}

/// <summary>What ran and who changed which schedule, newest first. Needs CAN_MANAGE_JOBS.</summary>
public sealed class JobHistoryService(IJobScheduleRepository repository, JobCatalog catalog, ICurrentUser currentUser)
    : IJobHistoryService
{
    public const int MaxPageSize = 100;
    public const int MaxExportRows = 10_000;

    public async Task<Result<PagedResult<JobRunHistoryResponse>>> ListRunsAsync(JobHistoryFilter filter, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (Check(filter) is { } problem) return Result<PagedResult<JobRunHistoryResponse>>.Failure(problem);
        var (current, size) = Paging(page, pageSize);
        var (items, total) = await repository.ListRunsAsync(RunFilter(filter), (current - 1) * size, size, cancellationToken);
        var people = await repository.PeopleAsync(JobViews.UserIds(items.Select(run => run.TriggeredByUserId)), cancellationToken);
        return Result<PagedResult<JobRunHistoryResponse>>.Success(
            new(items.Select(run => RunView(run, people)).ToList(), current, Pages(total, size), size, total));
    }

    public async Task<Result<PagedResult<JobChangeHistoryResponse>>> ListChangesAsync(JobHistoryFilter filter, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        if (Check(filter) is { } problem) return Result<PagedResult<JobChangeHistoryResponse>>.Failure(problem);
        var (current, size) = Paging(page, pageSize);
        var (items, total) = await repository.ListChangesAsync(ChangeFilter(filter), (current - 1) * size, size, cancellationToken);
        var people = await repository.PeopleAsync(JobViews.UserIds(items.Select(change => change.UserId)), cancellationToken);
        return Result<PagedResult<JobChangeHistoryResponse>>.Success(
            new(items.Select(change => ChangeView(change, people)).ToList(), current, Pages(total, size), size, total));
    }

    public async Task<Result<JobHistoryCountsResponse>> CountsAsync(JobHistoryFilter filter, CancellationToken cancellationToken)
    {
        if (Check(filter) is { } problem) return Result<JobHistoryCountsResponse>.Failure(problem);
        var shared = filter with { Result = null, Trigger = null, Kind = null };
        return Result<JobHistoryCountsResponse>.Success(new(
            await repository.CountRunsAsync(RunFilter(shared), cancellationToken),
            await repository.CountChangesAsync(ChangeFilter(shared), cancellationToken)));
    }

    public async Task<Result<string>> ExportRunsAsync(JobHistoryFilter filter, CancellationToken cancellationToken)
    {
        if (Check(filter) is { } problem) return Result<string>.Failure(problem);
        var zone = await ZoneAsync(cancellationToken);
        var (items, _) = await repository.ListRunsAsync(RunFilter(filter), 0, MaxExportRows, cancellationToken);
        var people = await repository.PeopleAsync(JobViews.UserIds(items.Select(run => run.TriggeredByUserId)), cancellationToken);
        var csv = new StringBuilder();
        csv.AppendLine($"Started ({Csv(zone.Id)}),Feature,Job,Trigger,Triggered by,Result,Overtime,Duration (s),Output,Error type");
        foreach (var run in items.Select(run => RunView(run, people)))
        {
            csv.AppendLine(string.Join(',',
                Local(run.StartedAt, zone), Csv(run.FeatureName), Csv(run.JobName), run.Trigger == JobRunTrigger.RunNow ? "Run now" : "On schedule",
                Csv(run.TriggeredBy?.Email), run.Status.ToString(), run.IsOvertime ? "yes" : "no",
                run.DurationMs is long ms ? (ms / 1000d).ToString("0.###", CultureInfo.InvariantCulture) : "",
                Csv(run.Output), Csv(run.ErrorType)));
        }
        return Result<string>.Success(csv.ToString());
    }

    public async Task<Result<string>> ExportChangesAsync(JobHistoryFilter filter, CancellationToken cancellationToken)
    {
        if (Check(filter) is { } problem) return Result<string>.Failure(problem);
        var zone = await ZoneAsync(cancellationToken);
        var (items, _) = await repository.ListChangesAsync(ChangeFilter(filter), 0, MaxExportRows, cancellationToken);
        var people = await repository.PeopleAsync(JobViews.UserIds(items.Select(change => change.UserId)), cancellationToken);
        var csv = new StringBuilder();
        csv.AppendLine($"Time ({Csv(zone.Id)}),Person,Feature,Job,Change,Before,After");
        foreach (var item in items)
        {
            var change = ChangeView(item, people);
            csv.AppendLine(string.Join(',',
                Local(change.ChangedAt, zone), Csv(change.ChangedBy?.Email ?? (item.UserId is null ? "Lumora" : null)),
                Csv(change.FeatureName), Csv(change.JobName ?? (change.JobKey is null ? "All jobs" : null)), change.Kind.ToString(),
                Csv(change.Before), Csv(change.After)));
        }
        return Result<string>.Success(csv.ToString());
    }

    private bool CanManage => currentUser.Permissions.Contains(Permissions.Jobs.Manage, StringComparer.Ordinal);

    private AppError? Check(JobHistoryFilter filter) =>
        !CanManage ? JobErrors.Forbidden : filter.From >= filter.To ? JobErrors.InvalidRange : null;

    private static (int Page, int Size) Paging(int page, int pageSize) => (Math.Max(1, page), Math.Clamp(pageSize, 1, MaxPageSize));

    private static int Pages(int total, int size) => total == 0 ? 0 : (total + size - 1) / size;

    /// <summary>The job keys the filters allow; null when they allow every job (and changes to all jobs).</summary>
    private IReadOnlyCollection<string>? Keys(JobHistoryFilter filter)
    {
        var keys = NamedKeys(filter);
        if (filter.JobKeys is not { } chosen) return keys;
        var set = chosen.Where(key => !string.IsNullOrWhiteSpace(key)).Select(key => key.Trim()).ToHashSet(StringComparer.Ordinal);
        return keys is null ? set.ToList() : keys.Where(set.Contains).ToList();
    }

    private IReadOnlyCollection<string>? NamedKeys(JobHistoryFilter filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.JobKey)) return [filter.JobKey.Trim()];
        var search = filter.Search?.Trim();
        if (string.IsNullOrEmpty(search) && string.IsNullOrWhiteSpace(filter.FeatureKey)) return null;
        return catalog.Jobs.Select(job => job.Definition)
            .Where(job => string.IsNullOrWhiteSpace(filter.FeatureKey) || job.FeatureKey == filter.FeatureKey)
            .Where(job => string.IsNullOrEmpty(search) ||
                job.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                job.FeatureName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                job.Key.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Select(job => job.Key).ToList();
    }

    private JobRunFilter RunFilter(JobHistoryFilter filter) => new(Keys(filter),
        filter.Result is { } result and not JobRunResultFilter.Overtime ? (JobRunStatus)(int)result : null,
        filter.Result == JobRunResultFilter.Overtime ? true : null,
        filter.Trigger, filter.From, filter.To);

    private JobScheduleChangeFilter ChangeFilter(JobHistoryFilter filter) => new(Keys(filter), filter.Kind, filter.From, filter.To);

    private JobRunHistoryResponse RunView(JobRunEntity run, IReadOnlyDictionary<Guid, JobPerson> people)
    {
        var job = catalog.Find(run.JobKey)?.Definition;
        return new(run.Id, run.JobKey, job?.Name ?? run.JobKey, job?.FeatureKey ?? string.Empty, job?.FeatureName ?? string.Empty,
            run.Trigger, JobViews.Person(run.TriggeredByUserId, people), run.Status, run.IsOvertime, run.StartedAt, run.FinishedAt,
            JobViews.DurationMs(run), run.Output, run.ErrorType, run.OutputKind, run.OutputCount);
    }

    private JobChangeHistoryResponse ChangeView(JobScheduleChangeEntity change, IReadOnlyDictionary<Guid, JobPerson> people)
    {
        var job = catalog.Find(change.JobKey)?.Definition;
        return new(change.Id, change.ChangedAt, JobViews.Person(change.UserId, people), change.JobKey,
            change.JobKey is null ? null : job?.Name ?? change.JobKey, job?.FeatureKey, job?.FeatureName, change.Kind, change.Before,
            change.After);
    }

    private async Task<TimeZoneInfo> ZoneAsync(CancellationToken cancellationToken) =>
        JobCron.ZoneOrDefault((await repository.GetSettingsAsync(cancellationToken))?.TimeZone);

    private static string Local(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone)
            .ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Csv(string? value) => EmailSettingsService.Csv(value);
}
