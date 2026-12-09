using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// When each of Configure's packing settings was last saved and by whom, now that the Heuristics page that kept their history is gone.
public static class RecallSettingHistory
{
    public sealed record Saved(string Setting, DateTimeOffset? At, string Source);

    // "Last saved: similarity threshold 2026-11-21 13:57 by the owner · turns before each not saved, its default in
    // force"
    public static string Line(IEnumerable<Saved> settings, Func<DateTimeOffset, string> clock)
        => "Last saved: " + string.Join(" · ", settings.Select(setting => setting.At is { } at
            ? $"{setting.Setting} {clock(at)} by {(setting.Source.Length > 0 ? setting.Source : "nobody named")}"
            : $"{setting.Setting} not saved, its default in force"));
}
