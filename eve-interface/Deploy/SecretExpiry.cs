using System;
using System.Globalization;
using System.Text.Json;


namespace maas.Deploy;

// Two steps watch a vault secret's expiry on different windows; one copy of this arithmetic keeps either from
// rounding the other way and muting a warning.
internal static class SecretExpiry
{
    // Null is a real answer because Key Vault leaves exp unset by default. The value is Unix seconds,
    // and a misread would push the expiry out and mute the warning.
    internal static DateTimeOffset? Read(string armBody)
    {
        using var document = JsonDocument.Parse(armBody);

        string? raw = PermanentResourceCheck.ReadPath(document.RootElement, "properties.attributes.exp");

        if (string.IsNullOrWhiteSpace(raw) || !long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds))
            return null;

        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    internal static bool IsExpired(DateTimeOffset? expiry, DateTimeOffset now)
        => expiry is { } when && when <= now;

    internal static bool ExpiresWithin(DateTimeOffset? expiry, DateTimeOffset now, int days)
        => expiry is { } when && when > now && when - now <= TimeSpan.FromDays(days);

    // The number of days is given as well as the date, so the warning is understood at a glance.
    internal static string Describe(DateTimeOffset? expiry, DateTimeOffset now, int warnWithinDays)
    {
        if (expiry is not { } when)
            return "no expiry is set on this secret, so nothing can warn before it stops working";

        string date = when.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (when <= now)
            return $"expired on {date}, {Days(now - when)} ago";

        var remaining = when - now;

        return remaining <= TimeSpan.FromDays(warnWithinDays)
            ? $"expires on {date}, in {Days(remaining)} - replace it before then"
            : $"expires on {date}, in {Days(remaining)}";
    }

    // Rounded UP, so a key with eleven hours left reads "in 1 day" rather than "in 0 days". Zero
    // days is the one answer this must never give for a key that still works.
    internal static string Days(TimeSpan span)
    {
        int days = (int)Math.Ceiling(Math.Abs(span.TotalDays));
        return days == 1 ? "1 day" : $"{days} days";
    }
}
