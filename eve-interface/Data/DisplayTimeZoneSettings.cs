using System;
using System.Collections.Generic;
using System.Globalization;

namespace maas.Data;

// One display clock for the desktop: Kusto values stay UTC, and only the last-inch
// rendering moves them into the zone the owner chose on Configure.
public static class DisplayTimeZoneSettings
{
    public const string DefaultZone = "America/Chicago";

    public static IReadOnlyList<string> Choices(string? current = null)
        => SpeakerTimeZoneSettings.Choices(current);

    public static bool IsAllowed(string? zone)
        => SpeakerTimeZoneSettings.IsAllowed(zone) && ResolveZone(zone) is not null;

    public static string Normalize(string? zone)
        => IsAllowed(zone) ? zone!.Trim() : DefaultZone;

    public static string? RefusalFor(string? zone)
        => IsAllowed(zone)
            ? null
            : $"The display time zone takes an IANA identifier, such as {DefaultZone}. "
              + $"\"{zone?.Trim() ?? string.Empty}\" was not saved.";

    public static TimeZoneInfo? ResolveZone(string? zone)
    {
        string id = string.IsNullOrWhiteSpace(zone) ? DefaultZone : zone.Trim();

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }

    public static string Format(DateTimeOffset value, string? zone, string format)
    {
        if (value == DateTimeOffset.MinValue)
            return "unknown";

        var timeZone = ResolveZone(zone) ?? ResolveZone(DefaultZone)!;
        var converted = TimeZoneInfo.ConvertTime(value, timeZone);

        return converted.ToString(format, CultureInfo.InvariantCulture) + " " + ShortName(timeZone, converted);
    }

    public static string FormatClock(DateTimeOffset value, string? zone)
        => Format(value, zone, "HH:mm:ss");

    public static string ShortName(TimeZoneInfo zone, DateTimeOffset converted)
    {
        if (string.Equals(zone.Id, DefaultZone, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(zone.Id, "Central Standard Time", StringComparison.OrdinalIgnoreCase))
            return zone.IsDaylightSavingTime(converted) ? "CDT" : "CST";

        if (converted.Offset == TimeSpan.Zero)
            return "UTC";

        string sign = converted.Offset < TimeSpan.Zero ? "-" : "+";
        return "UTC" + sign + converted.Offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
    }
}

public static class DisplayClock
{
    public static string TimeZone { get; set; } = DisplayTimeZoneSettings.DefaultZone;

    public static string Format(DateTimeOffset value, string format)
        => DisplayTimeZoneSettings.Format(value, TimeZone, format);

    public static string Clock(DateTimeOffset value)
        => DisplayTimeZoneSettings.FormatClock(value, TimeZone);

    // The time in the display zone with no zone name after it, for text such as a name that is built from it.
    public static DateTimeOffset InZone(DateTimeOffset value)
        => TimeZoneInfo.ConvertTime(value, DisplayTimeZoneSettings.ResolveZone(TimeZone) ?? DisplayTimeZoneSettings.ResolveZone(DisplayTimeZoneSettings.DefaultZone)!);
}
