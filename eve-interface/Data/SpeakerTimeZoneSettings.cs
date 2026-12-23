using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace maas.Data;

// The speaker's time zone, which Analyze needs because "tonight" is a wall clock, not an instant; set on Configure and sent with each turn.
public static class SpeakerTimeZoneSettings
{
    // NEVER GUESS UTC. A zone that is hours wrong reads exactly like a zone that is right, so a caller
    // with none says so and skips Analyze instead.
    public const string NotConfigured = "not configured - Analyze will be skipped";

    // An IANA identifier: "America/Denver", "Europe/London", or a bare "UTC". Validated rather than
    // passed through because Azure Data Explorer rejects an unknown zone and the whole call fails with it.
    private static readonly Regex ZoneId =
        new(@"^[A-Za-z][A-Za-z0-9_+-]*(/[A-Za-z0-9_+-]+)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public const string Fallback = "UTC";

    // The zone this computer is in, as KQL names zones. Windows ids are converted rather than mapped by
    // hand; a zone that will not convert falls back to UTC, which is wrong by hours but never by a day.
    public static string FromThisComputer()
        => TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out string? iana) && !string.IsNullOrWhiteSpace(iana)
            ? iana
            : IsAllowed(TimeZoneInfo.Local.Id) ? TimeZoneInfo.Local.Id : Fallback;

    public static bool IsAllowed(string? zone)
        => !string.IsNullOrWhiteSpace(zone) && ZoneId.IsMatch(zone.Trim());

    public static string Normalize(string? zone)
        => IsAllowed(zone) ? zone!.Trim() : FromThisComputer();

    // Built from the machine's zone table converted to IANA, because a hand-kept list goes stale; an id that will not convert is dropped since it could not be saved.
    // `current` is folded in so a zone already stored stays selectable rather than silently replaced when the tab opens.
    public static IReadOnlyList<string> Choices(string? current = null)
    {
        var zones = new SortedSet<string>(StringComparer.Ordinal) { Fallback };

        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            // Windows lists its own ids and Linux lists IANA's, so a zone already named in IANA is taken as it is.
            string? iana = zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out string? converted) ? converted : null;
            if (IsAllowed(iana))
                zones.Add(iana!);
        }

        if (IsAllowed(current))
            zones.Add(current!.Trim());

        return [.. zones];
    }

    // Null when the zone may be saved and deployed; otherwise why it may not, in the words the tab shows.
    public static string? RefusalFor(string? zone)
        => IsAllowed(zone)
            ? null
            : $"The speaker's time zone takes an IANA identifier, such as America/Denver. "
              + $"\"{zone?.Trim() ?? string.Empty}\" was not saved.";
}
