using System.Globalization;
using Lumora.Core.Application.Common;

namespace Lumora.Core.Application.Features.Ontology.Automations;

/// <summary>
/// A five-field UTC cron expression ("minute hour day-of-month month day-of-week"): numbers, "*", lists ("1,15"),
/// ranges ("1-5") and steps ("*/15", "0-30/10"). Day of week 0 or 7 is Sunday. When both day fields are restricted a
/// day matches either, as in standard cron. Schedules more frequent than every five minutes are refused.
/// </summary>
public sealed class CronSchedule
{
    public const int MinimumIntervalMinutes = 5;
    private readonly bool[] _minutes, _hours, _days, _months, _weekdays;
    private readonly bool _anyDay, _anyWeekday;

    private CronSchedule(bool[] minutes, bool[] hours, bool[] days, bool[] months, bool[] weekdays, bool anyDay, bool anyWeekday)
    {
        (_minutes, _hours, _days, _months, _weekdays, _anyDay, _anyWeekday) = (minutes, hours, days, months, weekdays, anyDay, anyWeekday);
    }

    public static CronSchedule? TryParse(string? expression, out string? error) => TryParse(expression, out error, "UTC");

    /// <summary>Parses a schedule read in <paramref name="timeZone"/> (only named in the error text).</summary>
    public static CronSchedule? TryParse(string? expression, out string? error, string timeZone)
    {
        var schedule = TryParse(expression, timeZone, out AppError? problem);
        error = problem?.Message;
        return schedule;
    }

    /// <summary>Parses a schedule; <paramref name="problem"/> names what is wrong with a code (CRON_*) the web words.</summary>
    public static CronSchedule? TryParse(string? expression, string timeZone, out AppError? problem)
    {
        problem = null;
        var fields = (expression ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5)
        {
            problem = AppError.Validation("CRON_FIELD_COUNT",
                $"A schedule has five fields: minute hour day-of-month month day-of-week ({timeZone}).", ("timeZone", timeZone));
            return null;
        }
        var minutes = Field(fields[0], 0, 59, "minute", "MINUTE", ref problem);
        var hours = Field(fields[1], 0, 23, "hour", "HOUR", ref problem);
        var days = Field(fields[2], 1, 31, "day of month", "DAY_OF_MONTH", ref problem);
        var months = Field(fields[3], 1, 12, "month", "MONTH", ref problem);
        var weekdays = Field(fields[4], 0, 7, "day of week", "DAY_OF_WEEK", ref problem);
        if (problem is not null) return null;
        weekdays![0] |= weekdays[7];
        var schedule = new CronSchedule(minutes!, hours!, days!, months!, weekdays, fields[2] == "*", fields[4] == "*");
        // Two consecutive runs closer than the minimum (checked over a day of minutes) are refused.
        var first = schedule.Next(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc));
        if (first is { } start && schedule.Next(start) is { } next && (next - start).TotalMinutes < MinimumIntervalMinutes)
        {
            problem = AppError.Validation("CRON_TOO_FREQUENT",
                $"A schedule may run at most every {MinimumIntervalMinutes} minutes.", ("minutes", MinimumIntervalMinutes));
            return null;
        }
        return schedule;
    }

    // The first matching minute strictly after the given time; null when none within five years (for example 31 Feb).
    public DateTime? Next(DateTime after)
    {
        var time = new DateTime(after.Year, after.Month, after.Day, after.Hour, after.Minute, 0, DateTimeKind.Utc).AddMinutes(1);
        var limit = time.AddYears(5);
        while (time < limit)
        {
            if (!_months[time.Month]) { time = new DateTime(time.Year, time.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1); continue; }
            if (!DayMatches(time)) { time = time.Date.AddDays(1); continue; }
            if (!_hours[time.Hour]) { time = time.Date.AddHours(time.Hour + 1); continue; }
            if (!_minutes[time.Minute]) { time = time.AddMinutes(1); continue; }
            return time;
        }
        return null;
    }

    private bool DayMatches(DateTime time)
    {
        var day = _days[time.Day];
        var weekday = _weekdays[(int)time.DayOfWeek];
        if (_anyDay && _anyWeekday) return true;
        if (_anyDay) return weekday;
        if (_anyWeekday) return day;
        return day || weekday;
    }

    // field: the code part for this field (CRON_<field>_…); name: its English name for the message.
    private static bool[]? Field(string text, int min, int max, string name, string field, ref AppError? problem)
    {
        if (problem is not null) return null;
        var set = new bool[max + 1];
        foreach (var part in text.Split(','))
        {
            var (range, stepText) = part.Split('/') is { Length: 2 } pieces ? (pieces[0], pieces[1]) : (part, null);
            var step = 1;
            if (stepText is not null && (!int.TryParse(stepText, NumberStyles.None, CultureInfo.InvariantCulture, out step) || step < 1))
            {
                problem = AppError.Validation($"CRON_{field}_STEP_INVALID", $"The {name} step '{stepText}' is not a positive number.",
                    ("step", stepText));
                return null;
            }
            int from, to;
            if (range == "*") (from, to) = (min, max);
            else if (range.Split('-') is { Length: 2 } bounds &&
                     int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out from) &&
                     int.TryParse(bounds[1], NumberStyles.None, CultureInfo.InvariantCulture, out to)) { }
            else if (int.TryParse(range, NumberStyles.None, CultureInfo.InvariantCulture, out from)) to = stepText is null ? from : max;
            else
            {
                problem = AppError.Validation($"CRON_{field}_VALUE_INVALID", $"The {name} '{range}' is not valid.", ("value", range));
                return null;
            }
            if (from < min || to > max || from > to)
            {
                problem = AppError.Validation($"CRON_{field}_OUT_OF_RANGE", $"The {name} must be between {min} and {max}.",
                    ("min", min), ("max", max));
                return null;
            }
            for (var value = from; value <= to; value += step) set[value] = true;
        }
        return set;
    }
}
