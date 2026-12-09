using System;
using System.Collections.Generic;
using System.Linq;

namespace maas.Data;

// The status bar's one line: what is running, else a failure while it is still news, with the log sink's trouble beside either, each part short and
// set apart by a pipe so the line fits.
public static class FooterStatus
{
    // A failure stops being news after this long, so a finished problem does not sit on the bar for the rest of the day.
    public static readonly TimeSpan FailureShownFor = TimeSpan.FromMinutes(2);

    public const string Separator = " | ";

    // Every table footer's "Newest 4 minutes old": how old its newest row is, not a clock, so no one does the sum.
    public static string Newest(DateTimeOffset newest, DateTimeOffset now) => $"Newest {Age(now - newest)}";

    // How old something is in whole units, the largest two that apply.
    public static string Age(TimeSpan age)
    {
        static string Count(int count, string unit) => count == 1 ? $"1 {unit}" : $"{count} {unit}s";
        if (age < TimeSpan.FromMinutes(1))
            return "under a minute old";
        if (age < TimeSpan.FromHours(1))
            return $"{Count((int)age.TotalMinutes, "minute")} old";
        if (age < TimeSpan.FromDays(1))
            return age.Minutes == 0 ? $"{Count((int)age.TotalHours, "hour")} old" : $"{Count((int)age.TotalHours, "hour")} {Count(age.Minutes, "minute")} old";
        return age.Hours == 0 ? $"{Count((int)age.TotalDays, "day")} old" : $"{Count((int)age.TotalDays, "day")} {Count(age.Hours, "hour")} old";
    }

    public static string Line(
        IReadOnlyCollection<string> activities,
        string? lastFailure,
        DateTimeOffset? failedAt,
        string? logSinkLine,
        DateTimeOffset now)
    {
        bool failureIsNews = !string.IsNullOrWhiteSpace(lastFailure) && failedAt is { } at && now - at < FailureShownFor;

        string status = activities.Count switch
        {
            0 => failureIsNews ? lastFailure! : string.Empty,
            1 => activities.First(),
            _ => string.Join(Separator, activities.Take(3)) + (activities.Count > 3 ? $"{Separator}{activities.Count - 3} more" : string.Empty)
        };

        if (activities.Count > 0 && failureIsNews)
            status += Separator + "Last failure: " + lastFailure;

        if (!string.IsNullOrWhiteSpace(logSinkLine))
            status = status.Length == 0 ? logSinkLine! : status + Separator + logSinkLine;

        return status;
    }

    // The page's line, unless the status line already says it, as the Test page's verdict does while it is news.
    public static string PageLineShown(string? pageLine, string? statusLine)
        => string.IsNullOrWhiteSpace(pageLine) || (statusLine ?? string.Empty).Contains(pageLine.Trim(), StringComparison.Ordinal) ? string.Empty : pageLine;

    // Status parts set apart as the status rules say, the empty ones left out; a table's footer and the window's line join them alike.
    public static string Join(params string?[] parts)
        => string.Join(Separator, parts.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part!.Trim()));

    // One left-aligned line, the run's news before the page's own, so status always reads in the same place.
    public static string Combined(string? statusLine, string? pageLine)
    {
        string status = statusLine ?? string.Empty;
        string page = PageLineShown(pageLine, status);
        if (string.IsNullOrWhiteSpace(status))
            return page;
        return page.Length == 0 ? status : status + Separator + page;
    }
}

// What the footer's colour says: nothing going on, something running, a result that is news, or a failure that is.
public enum FooterState
{
    Resting,
    Running,
    Succeeded,
    Failed,
}

// The one progress bar and its line, at the foot of every page: what is running, how far along when that is known, a recent failure and
// the log sink's trouble. Pages say their results; anything still going on is said here alone.
public sealed class FooterProgress
{
    private readonly Dictionary<int, string> _activities = new();
    private int _nextId;
    private string? _lastFailure;
    private DateTimeOffset? _failedAt;
    private string? _lastResult;
    private DateTimeOffset? _resultAt;

    // Null while nothing running knows how far along it is, so the bar moves without claiming how much is left.
    public double? Fraction { get; set; }

    public string? LogSinkLine { get; set; }

    // The line says what is happening, not which page asked.
    public int Begin(string activity)
    {
        int id = ++_nextId;
        _lastFailure = null;
        _lastResult = null;
        _activities[id] = activity;
        return id;
    }

    public void Update(int id, string line)
    {
        if (_activities.ContainsKey(id))
            _activities[id] = line;
    }

    public void Complete(int id) => _activities.Remove(id);

    public void Fail(int? id, string failure, DateTimeOffset at)
    {
        if (id is int running)
            _activities.Remove(running);
        _lastFailure = failure;
        _failedAt = at;
    }

    // A finished run's verdict, said on the line while it is news and nothing runs, so the page need not say it again.
    public void Report(string result, DateTimeOffset at)
    {
        _lastResult = result;
        _resultAt = at;
    }

    public bool IsRunning(int id) => _activities.ContainsKey(id);

    public bool BarShown => _activities.Count > 0;

    // A failure is said in red while it is news, so it is seen rather than read past.
    public bool FailureIsNews(DateTimeOffset now) => _lastFailure is not null && _failedAt is { } failed && now - failed < FooterStatus.FailureShownFor;

    public bool BarMoving => Fraction is null;

    // Running outranks a failure, a failure a result; the log sink's trouble reads as a failure while nothing runs.
    public FooterState State(DateTimeOffset now)
    {
        if (_activities.Count > 0)
            return FooterState.Running;
        if (FailureIsNews(now) || !string.IsNullOrWhiteSpace(LogSinkLine))
            return FooterState.Failed;
        return _lastResult is not null && _resultAt is { } at && now - at < FooterStatus.FailureShownFor ? FooterState.Succeeded : FooterState.Resting;
    }

    public double BarPercent => Math.Clamp(Fraction ?? 0, 0, 1) * 100;

    // A failure that is news outranks a result; a result is said only while nothing runs.
    public string Line(DateTimeOffset now)
    {
        return _activities.Count == 0 && !FailureIsNews(now) && _lastResult is not null
            ? FooterStatus.Line([], _lastResult, _resultAt, LogSinkLine, now)
            : FooterStatus.Line(_activities.Values.ToArray(), _lastFailure, _failedAt, LogSinkLine, now);
    }
}
