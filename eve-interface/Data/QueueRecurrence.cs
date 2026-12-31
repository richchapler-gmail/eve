using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace maas.Data;

// When a queue item is due, and the day a recurring one comes round again, read from its Due and the words of its Recurrence.
public static class QueueRecurrence
{
    // The queue's days and hours are the owner's.
    public static TimeZoneInfo Zone { get; } = DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone) ?? TimeZoneInfo.Utc;

    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Clock = new(@"\b(?<hour>\d{1,2})(:(?<minute>\d\d))? ?(?<half>AM|PM)\b", Plain);
    private static readonly Regex WithinTheDay = new(@"\b(hourly|hours?|minutes?)\b", Plain);
    private static readonly Regex Counted = new(@"\bevery (?<count>\d{1,3}) (?<unit>day|week|month|year)s?\b", Plain);
    private static readonly Regex Weekday = new(@"\b(?<day>Sunday|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday)s?\b", Plain);
    private static readonly (Regex Words, string Unit, int Count)[] Named =
    [
        (new(@"\b(daily|nightly|every (day|night|morning|evening))\b", Plain), "day", 1),
        (new(@"\b(weekly|every week)\b", Plain), "week", 1),
        (new(@"\b(monthly|every month)\b", Plain), "month", 1),
        (new(@"\b(quarterly|every quarter)\b", Plain), "month", 3),
        (new(@"\b(yearly|annually|every year)\b", Plain), "year", 1),
    ];

    public static DateOnly? Day(string due)
        => DateOnly.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime);

    // Due from the start of its day, or from the hour its Recurrence names; one with no day is never due, since something else runs it.
    public static bool IsDue(QueueItem item, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (Day(item.Due) is not { } day || day > Today(now))
            return false;
        return day < Today(now) || TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime) >= Hour(item.Recurrence);
    }

    private static TimeOnly Hour(string recurrence)
    {
        if (Clock.Match(recurrence) is not { Success: true } found || int.Parse(found.Groups["hour"].Value, CultureInfo.InvariantCulture) is not ((>= 1 and <= 12) and var hour))
            return TimeOnly.MinValue;
        int minute = found.Groups["minute"].Success ? int.Parse(found.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
        return new TimeOnly(hour % 12 + (found.Groups["half"].Value.StartsWith("P", StringComparison.OrdinalIgnoreCase) ? 12 : 0), Math.Min(minute, 59));
    }

    // The next day after today, counted on from the day it was due, so one finished late keeps its day and rounds that were missed don't pile up.
    // Null when the words name no whole number of days, or a weekday in a month or a year, which no count of days gives.
    public static DateOnly? Next(string recurrence, DateOnly due, DateOnly today)
    {
        if (WithinTheDay.IsMatch(recurrence))
            return null;
        (string Unit, int Count)? step = Counted.Match(recurrence) is { Success: true } counted
            ? (counted.Groups["unit"].Value.ToLowerInvariant(), int.Parse(counted.Groups["count"].Value, CultureInfo.InvariantCulture))
            : Array.Find(Named, each => each.Words.IsMatch(recurrence)) is { Words: not null } named ? (named.Unit, named.Count) : null;
        DayOfWeek? weekday = Weekday.Match(recurrence) is { Success: true } said ? Enum.Parse<DayOfWeek>(said.Groups["day"].Value, ignoreCase: true) : null;
        if (weekday is { } wanted && step is null or ("week", 1))
        {
            var day = (due > today ? due : today).AddDays(1);
            while (day.DayOfWeek != wanted)
                day = day.AddDays(1);
            return day;
        }
        if (step is not { Count: > 0 } every || (weekday is not null && every.Unit is "month" or "year"))
            return null;
        // Counted from the first day each time, so a 31st is not worn down to a 28th by the months between.
        DateOnly After(int rounds) => every.Unit switch
        {
            "day" => due.AddDays(every.Count * rounds),
            "week" => due.AddDays(7 * every.Count * rounds),
            "month" => due.AddMonths(every.Count * rounds),
            _ => due.AddYears(every.Count * rounds),
        };
        int round = 1;
        while (After(round) <= today)
            round++;
        return After(round);
    }
}
