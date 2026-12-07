using Lumora.Core.Application.Common;
using Lumora.Core.Application.Errors;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Jobs;

public sealed record JobPersonResponse(Guid UserId, string Name, string Email, string? AvatarUrl);

public sealed record JobRunResponse(
    Guid Id,
    string JobKey,
    JobRunTrigger Trigger,
    JobPersonResponse? TriggeredBy,
    JobRunStatus Status,
    bool IsOvertime,
    DateTime StartedAt,
    DateTime? FinishedAt,
    long? DurationMs,
    int MaxDurationMinutes,
    string? Output,
    string? ErrorType,
    string? OutputKind = null,
    int? OutputCount = null);

/// <summary>An assigned job and its schedule. Times are UTC; <see cref="JobListResponse.TimeZone"/> says how to show them.</summary>
public sealed record JobResponse(
    string Key,
    string Name,
    string Description,
    string FeatureKey,
    string FeatureName,
    string Cron,
    bool IsEnabled,
    int? MaxDurationMinutes,
    int DefaultMaxDurationMinutes,
    string DefaultCron,
    DateTime? NextRunAt,
    bool RunNowPending,
    JobRunResponse? CurrentRun,
    DateTime? LastRunAt,
    JobRunStatus? LastRunStatus,
    DateTime UpdatedAt,
    JobPersonResponse? UpdatedBy,
    /// <summary>The settings the description mentions (for example <c>days</c>), for the web's translated text.</summary>
    IReadOnlyDictionary<string, string>? DescriptionValues = null);

public sealed record JobListResponse(string TimeZone, IReadOnlyList<JobResponse> Jobs, int UnassignedCount);

public sealed record JobDetailResponse(JobResponse Job, IReadOnlyList<JobRunResponse> RecentRuns);

/// <summary>A job declared in code, assigned or not (what Assign offers).</summary>
public sealed record JobDefinitionResponse(
    string Key,
    string Name,
    string Description,
    string DefaultCron,
    int DefaultMaxDurationMinutes,
    bool IsAssigned,
    IReadOnlyDictionary<string, string>? DescriptionValues = null);

public sealed record JobFeatureResponse(string Key, string Name, IReadOnlyList<JobDefinitionResponse> Jobs);

public sealed record SaveJobScheduleRequest(string? Cron, bool IsEnabled, int? MaxDurationMinutes);

public sealed record AssignJobRequest(string? JobKey, string? Cron, bool IsEnabled, int? MaxDurationMinutes);

public sealed record PreviewJobScheduleRequest(string? Cron);

/// <param name="ErrorCode">What is wrong (CRON_*), for the web's wording; <paramref name="Error"/> is the English text.</param>
public sealed record JobSchedulePreviewResponse(string Cron, bool IsValid, string? Error, IReadOnlyList<DateTime> NextRuns,
    string? ErrorCode = null, IReadOnlyDictionary<string, string>? ErrorValues = null);

public sealed record JobSettingsResponse(string TimeZone, DateTime? UpdatedAt, JobPersonResponse? UpdatedBy);

public sealed record UpdateJobSettingsRequest(string? TimeZone);

public sealed record JobRunHistoryResponse(
    Guid Id,
    string JobKey,
    string JobName,
    string FeatureKey,
    string FeatureName,
    JobRunTrigger Trigger,
    JobPersonResponse? TriggeredBy,
    JobRunStatus Status,
    bool IsOvertime,
    DateTime StartedAt,
    DateTime? FinishedAt,
    long? DurationMs,
    string? Output,
    string? ErrorType,
    string? OutputKind = null,
    int? OutputCount = null);

public sealed record JobChangeHistoryResponse(
    Guid Id,
    DateTime ChangedAt,
    JobPersonResponse? ChangedBy,
    string? JobKey,
    string? JobName,
    string? FeatureKey,
    string? FeatureName,
    JobScheduleChangeKind Kind,
    string? Before,
    string? After);

/// <summary>Result filter of the run history: a status, or "Overtime".</summary>
public enum JobRunResultFilter
{
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    Interrupted = 4,
    Overtime = 5
}

/// <summary>
/// History filters. Search matches job and feature names (English) and keys; JobKeys limits to these jobs (the web
/// sends the jobs whose translated names match); From is inclusive, To exclusive (UTC).
/// </summary>
public sealed record JobHistoryFilter(
    string? Search = null,
    string? FeatureKey = null,
    string? JobKey = null,
    JobRunResultFilter? Result = null,
    JobRunTrigger? Trigger = null,
    JobScheduleChangeKind? Kind = null,
    DateTime? From = null,
    DateTime? To = null,
    IReadOnlyCollection<string>? JobKeys = null);

public sealed record JobHistoryCountsResponse(int Runs, int Changes);

public static class JobErrors
{
    public static readonly AppError Forbidden = new("JOB_FORBIDDEN", "You cannot manage background jobs.", ErrorType.Forbidden);
    public static readonly AppError NotFound = new("JOB_NOT_FOUND", "This job does not exist or is not assigned.", ErrorType.NotFound);
    public static readonly AppError UnknownJob = new("JOB_UNKNOWN_JOB", "This job is not declared.", ErrorType.NotFound);
    public static readonly AppError AlreadyAssigned = new("JOB_ALREADY_ASSIGNED", "This job is already assigned.", ErrorType.Conflict);
    public static readonly AppError AlreadyRunning = new("JOB_ALREADY_RUNNING", "This job is running now. Wait until it finishes.", ErrorType.Conflict);
    public static readonly AppError RunNowPending = new("JOB_RUN_NOW_PENDING", "A run of this job starts in a moment.", ErrorType.Conflict);
    public static readonly AppError InvalidMaxDuration = new AppError("JOB_INVALID_MAX_DURATION",
        $"The maximum duration must be between {JobScheduleEntity.MinMaxDurationMinutes} and {JobScheduleEntity.MaxMaxDurationMinutes} minutes.",
        ErrorType.Validation).WithValues(("min", JobScheduleEntity.MinMaxDurationMinutes), ("max", JobScheduleEntity.MaxMaxDurationMinutes));
    public static readonly AppError InvalidTimeZone = new("JOB_INVALID_TIME_ZONE", "Choose a time zone from the list.", ErrorType.Validation);
    public static readonly AppError InvalidRange = new("JOB_INVALID_RANGE", "The start date must be before the end date.", ErrorType.Validation);

    public static AppError InvalidCron(string? detail) =>
        new("JOB_INVALID_CRON", detail ?? "The schedule is not valid.", ErrorType.Validation);
}

/// <summary>Wakes the scheduler on this instance (after Run now or a schedule change) instead of waiting for its tick.</summary>
public interface IJobSchedulerSignal
{
    void Notify();
}
