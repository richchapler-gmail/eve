using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Controls;

// What the app's one popup holds: a line per thing under way, keyed by who raised it, because WinUI shows one dialog at a time and two waits at launch would collide.
// Kept apart from the dialog so what it shows and when it may close can be checked without a window.
public sealed class StatusPopupLines
{
    private readonly List<StatusPopupLine> _lines = [];

    public IReadOnlyList<StatusPopupLine> Lines => _lines;

    // The elapsed time a wait's first line ends with, " · 0:22" or " · 1:02:03", taken off so it stands by the spinner; a line without one keeps all.
    public static (string Text, string Time) SplitTime(string text)
    {
        string[] parts = (text ?? string.Empty).Split('\n');
        var found = System.Text.RegularExpressions.Regex.Match(parts[0], @"^(?<words>.*?)(?: · |: elapsed )(?<time>\d+:\d{2}(?::\d{2})?)s?$");
        if (!found.Success)
            return (text ?? string.Empty, string.Empty);
        parts[0] = found.Groups["words"].Value;
        return (string.Join('\n', parts), found.Groups["time"].Value);
    }

    // Shown while any line is not hidden; a line the person hid stays hidden until it ends or settles into a result.
    public bool IsShown => _lines.Any(line => !line.IsHidden);

    // A wait that must finish holds the popup open; a hideable wait or a settled result lets the person close it.
    public bool CanClose => _lines.All(line => !line.IsWaiting || line.CanHide);

    // "Hide" while something is still under way, so it is plain the work carries on; "Close" when only results are left.
    public string CloseButtonText => !CanClose ? string.Empty : _lines.Any(line => line.IsWaiting) ? "Hide" : "Close";

    public string Title => _lines.Where(line => !line.IsHidden).Select(line => line.Title).Distinct().ToArray() switch
    {
        [] => string.Empty,
        [var only] => only,
        _ => "Working..."
    };

    // Adds the line or replaces it in place; a result ends a hide, so a failure behind a hidden wait is seen.
    public void Show(string key, string title, string text, bool isWaiting, bool canHide = false)
    {
        int index = _lines.FindIndex(line => line.Key == key);
        bool hidden = index >= 0 && _lines[index].IsHidden && isWaiting;
        var line = new StatusPopupLine(key, title, text, isWaiting, canHide, hidden);
        if (index >= 0)
            _lines[index] = line;
        else
            _lines.Add(line);
    }

    public bool Has(string key) => _lines.Any(line => line.Key == key);

    public void End(string key) => _lines.RemoveAll(line => line.Key == key);

    // The person closed it: results are read and go, and waits that may be hidden carry on out of sight.
    public void CloseByPerson()
    {
        _lines.RemoveAll(line => !line.IsWaiting);
        for (int index = 0; index < _lines.Count; index++)
            _lines[index] = _lines[index] with { IsHidden = true };
    }
}

// One thing under way or finished: its heading, its sentence, whether a ring turns beside it, and whether the person may put it out of sight.
public sealed record StatusPopupLine(string Key, string Title, string Text, bool IsWaiting, bool CanHide, bool IsHidden);
