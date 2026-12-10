using System;

namespace maas.Data;

// What a source says of the file it serves, read without fetching it: its entity tag and when it last changed, either of which it may leave out.
public sealed record ServedVersion(string? Tag, DateTimeOffset? Modified)
{
    // The words kept beside a copy to name what was fetched, its tag where the source gives one, its time otherwise.
    public string? Name => Tag ?? Modified?.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
}

// What is kept of a copy in storage: when it was written and the tag it was fetched at, which a copy kept before tags were recorded lacks.
public sealed record KeptVersion(DateTimeOffset WrittenAt, string? Tag);

// Whether a copy in storage is the one its source serves now, so a download fetches only what changed and a file once kept stays.
public static class DownloadFreshness
{
    // Why the file must be fetched, or null when the copy kept is current. A source that names neither tag nor time keeps the copy it has,
    // since nothing says it changed; the same tag, or a source time no later than the copy, is current.
    public static string? FetchReason(ServedVersion served, KeptVersion? kept)
    {
        ArgumentNullException.ThrowIfNull(served);
        if (kept is null)
            return "no copy is kept";
        if (served.Tag is { } tag && kept.Tag is { } keptTag)
            return string.Equals(tag, keptTag, StringComparison.Ordinal) ? null : "its source serves a newer version";
        if (served.Modified is { } modified)
            return modified <= kept.WrittenAt ? null : $"its source changed {modified.ToUniversalTime():yyyy-MM-dd HH:mm} UTC, after the copy kept from {kept.WrittenAt.ToUniversalTime():yyyy-MM-dd HH:mm}";
        if (served.Tag is not null)
            return "the copy kept records no version to compare";
        return null;
    }
}
