namespace Lumora.Core.Domain.Entities;

/// <summary>
/// Where an account's chat usage windows start. Every tier measures model cost since <see cref="SessionStartedAt"/>
/// (a session opens with the first message after the previous one ended) and since the current week, which repeats
/// every seven days from <see cref="WeeklyAnchorAt"/>.
/// </summary>
public sealed class UsageWindowEntity
{
    public Guid UserId { get; set; }
    public DateTime? SessionStartedAt { get; set; }
    public DateTime? WeeklyAnchorAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
