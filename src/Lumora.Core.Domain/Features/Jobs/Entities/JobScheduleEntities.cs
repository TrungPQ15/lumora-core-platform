namespace Lumora.Core.Domain.Entities;

public enum JobRunStatus
{
    Running = 1,
    Succeeded = 2,
    Failed = 3,
    /// <summary>The instance running it stopped before the job finished.</summary>
    Interrupted = 4
}

public enum JobRunTrigger
{
    Schedule = 1,
    RunNow = 2
}

public enum JobScheduleChangeKind
{
    Assigned = 1,
    ScheduleChanged = 2,
    TurnedOn = 3,
    TurnedOff = 4,
    MaxDurationChanged = 5,
    Unassigned = 6,
    TimeZoneChanged = 7
}

/// <summary>
/// When a background job declared in code runs. One row per job; un-assigning marks it removed (the row stays, so the
/// job is not assigned again by default on the next start). Platform-wide: no tenant.
/// </summary>
public sealed class JobScheduleEntity
{
    public const int MaxJobKeyLength = 100;
    public const int MaxCronLength = 100;
    public const int MaxLeaseOwnerLength = 200;
    public const int MinMaxDurationMinutes = 5;
    public const int MaxMaxDurationMinutes = 720;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string JobKey { get; set; } = string.Empty;
    public string Cron { get; set; } = string.Empty;
    /// <summary>Off: the job runs only when someone asks for a run now.</summary>
    public bool IsEnabled { get; set; } = true;
    /// <summary>Null uses the job's default.</summary>
    public int? MaxDurationMinutes { get; set; }
    public bool IsRemoved { get; set; }
    public DateTime? NextRunAt { get; set; }
    public DateTime? RunNowRequestedAt { get; set; }
    public Guid? RunNowRequestedByUserId { get; set; }
    /// <summary>The instance running the job and until when it holds it; renewed while the job runs.</summary>
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public Guid? CurrentRunId { get; set; }
    public DateTime? LastRunAt { get; set; }
    public JobRunStatus? LastRunStatus { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Null when the scheduler assigned the job's default schedule.</summary>
    public Guid? UpdatedByUserId { get; set; }
}

/// <summary>One run of a background job.</summary>
public sealed class JobRunEntity
{
    public const int MaxOutputLength = 500;
    public const int MaxOutputKindLength = 40;
    public const int MaxErrorTypeLength = 200;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string JobKey { get; set; } = string.Empty;
    public JobRunTrigger Trigger { get; set; }
    public Guid? TriggeredByUserId { get; set; }
    public JobRunStatus Status { get; set; } = JobRunStatus.Running;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedAt { get; set; }
    /// <summary>The maximum duration when the run started; a longer run is Overtime.</summary>
    public int MaxDurationMinutes { get; set; }
    public bool IsOvertime { get; set; }
    /// <summary>A short, safe summary the job returns, in English (for example "Expired 3"); exports show it.</summary>
    public string? Output { get; set; }
    /// <summary>What the run reports, as a code the web words (for example "expired"); null for free text.</summary>
    public string? OutputKind { get; set; }
    /// <summary>How many things of <see cref="OutputKind"/> the run handled.</summary>
    public int? OutputCount { get; set; }
    /// <summary>The exception type of a failed run; never its message (it can hold private data).</summary>
    public string? ErrorType { get; set; }
    public string? LeaseOwner { get; set; }
}

/// <summary>Who changed a job's schedule (or the time zone of every job) and how.</summary>
public sealed class JobScheduleChangeEntity
{
    public const int MaxValueLength = 300;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public DateTime ChangedAt { get; set; } = DateTime.UtcNow;
    public Guid? UserId { get; set; }
    /// <summary>Null for a change that applies to every job (the time zone).</summary>
    public string? JobKey { get; set; }
    public JobScheduleChangeKind Kind { get; set; }
    /// <summary>
    /// Cron for schedule changes (Assigned: the cron, followed by <see cref="OffSuffix"/> when assigned off; Unassigned:
    /// the cron it had), minutes for maximum duration changes (empty = the job's default), IANA ids for time zones.
    /// </summary>
    public string? Before { get; set; }
    public string? After { get; set; }

    public const string OffSuffix = ";off";
}

/// <summary>The time zone every job schedule is read in (one row).</summary>
public sealed class JobSettingsEntity
{
    public const int SingletonId = 1;
    public const string DefaultTimeZone = "Asia/Ho_Chi_Minh";
    public const int MaxTimeZoneLength = 64;

    public int Id { get; set; } = SingletonId;
    public string TimeZone { get; set; } = DefaultTimeZone;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Guid? UpdatedByUserId { get; set; }
}
