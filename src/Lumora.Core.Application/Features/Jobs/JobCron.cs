using Lumora.Core.Application.Features.Ontology.Automations;
using Lumora.Core.Domain.Entities;

namespace Lumora.Core.Application.Features.Jobs;

/// <summary>Job schedules: five-field cron read in the jobs' time zone (wall-clock times, clock changes included).</summary>
public static class JobCron
{
    public static TimeZoneInfo? FindTimeZone(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= JobSettingsEntity.MaxTimeZoneLength &&
        TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;

    public static TimeZoneInfo ZoneOrDefault(string? id) =>
        FindTimeZone(id) ?? FindTimeZone(JobSettingsEntity.DefaultTimeZone) ?? TimeZoneInfo.Utc;

    public static CronSchedule? Parse(string? cron, TimeZoneInfo zone, out string? error) =>
        CronSchedule.TryParse(Normalize(cron), out error, zone.Id);

    /// <summary>Parses a schedule; <paramref name="problem"/> is a coded error (CRON_*) when it is not valid.</summary>
    public static CronSchedule? TryParse(string? cron, TimeZoneInfo zone, out Common.AppError? problem) =>
        CronSchedule.TryParse(Normalize(cron), zone.Id, out problem);

    /// <summary>Single spaces between the fields, so equal schedules compare equal.</summary>
    public static string Normalize(string? cron) =>
        string.Join(' ', (cron ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// The first run strictly after <paramref name="afterUtc"/>, in UTC. A wall-clock time skipped by a clock change
    /// does not run; a repeated one runs once.
    /// </summary>
    public static DateTime? NextUtc(CronSchedule schedule, TimeZoneInfo zone, DateTime afterUtc)
    {
        var after = DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc);
        // CronSchedule walks wall-clock values marked UTC; convert in and out of the zone around it.
        var cursor = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(after, zone), DateTimeKind.Utc);
        for (var attempt = 0; attempt < 1000; attempt++)
        {
            if (schedule.Next(cursor) is not { } next) return null;
            cursor = next;
            var wall = DateTime.SpecifyKind(next, DateTimeKind.Unspecified);
            if (zone.IsInvalidTime(wall)) continue;
            var utc = TimeZoneInfo.ConvertTimeToUtc(wall, zone);
            if (utc > after) return utc;
        }
        return null;
    }

    public static IReadOnlyList<DateTime> NextRunsUtc(CronSchedule schedule, TimeZoneInfo zone, DateTime afterUtc, int count)
    {
        var runs = new List<DateTime>(count);
        var cursor = afterUtc;
        while (runs.Count < count && NextUtc(schedule, zone, cursor) is { } next)
        {
            runs.Add(next);
            cursor = next;
        }
        return runs;
    }
}
