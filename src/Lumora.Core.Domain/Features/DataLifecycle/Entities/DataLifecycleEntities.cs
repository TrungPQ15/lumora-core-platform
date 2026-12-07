namespace Lumora.Core.Domain.Entities;

/// <summary>
/// How many days a kind of object stays in the trash before it is deleted for good (deletion and retention,
/// 2026-11-26). <see cref="TenantId"/> null is a platform kind (users, tenants, AI models). 0 days: kept until someone
/// deletes it from the trash. No row: the kind's default.
/// </summary>
public sealed class RetentionSettingEntity
{
    public const int MaxKindLength = 64;
    public const int MaxDays = 3650;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid? TenantId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public int Days { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

public enum DataPurgeStatus
{
    Queued = 1,
    Running = 2,
    Done = 3,
    Failed = 4
}

public enum DataPurgeReason
{
    /// <summary>Someone pressed "Delete permanently".</summary>
    Manual = 1,
    /// <summary>The retention period ended.</summary>
    Retention = 2
}

/// <summary>
/// A permanent deletion waiting for or done by the background work (queue "data-purge"): one object and everything
/// related to it. Kept after it ends as the record of what was deleted, when and by whom (the object's name included).
/// </summary>
public sealed class DataPurgeRequestEntity
{
    public const int MaxNameLength = 300;
    public const int MaxErrorLength = 500;

    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string Kind { get; set; } = string.Empty;
    public Guid TargetId { get; set; }
    /// <summary>The tenant of a tenant kind; null for a platform kind.</summary>
    public Guid? TenantId { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public DataPurgeReason Reason { get; set; }
    public DataPurgeStatus Status { get; set; } = DataPurgeStatus.Queued;
    public Guid? RequestedByUserId { get; set; }
    /// <summary>The tenant the request was made from (audit entries need one, also for platform kinds).</summary>
    public Guid AuditTenantId { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int Attempts { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
    public string? Error { get; set; }
}
