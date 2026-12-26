using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace maas.Data;

// One run the clock may start: the task on Claude it goes to, by the model that task runs, what it is for, and the words it is sent.
public sealed record WorkStart(string Task, string Key, string Words)
{
    // The item and the name to claim it under, both empty for a peer review, which claims nothing.
    public string ItemId { get; init; } = "";
    public string Name { get; init; } = "";

    // The changes a peer review is given, each by its number and title, so a new build of one is a change not yet given.
    public IReadOnlyList<string> Changes { get; init; } = [];
}

// Private, read by start_work on the five-minute clock: which item a developer is started on, under what name and on which model, and which finished
// changes a peer review is given. Plain tests and no model. decision-the-clock-starts-a-developer-only-on-what-is-marked-ready
public static class ReadyWork
{
    public const int MostAtWork = 4;
    public const int Names = 8;
    // Over this many finished changes waiting to go live, only mending, security and the move to the clock and Hearth may start.
    public const int MostFinishedWaiting = 5;

    public const string PeerReview = "Peer-Review";
    public static readonly string[] Tasks = [.. JobModels.Steps, PeerReview];

    public const int ChangesAReview = 5;
    public static readonly TimeSpan ReviewMayWait = TimeSpan.FromMinutes(30);

    // The word a Progress opens with when its item is written so anyone can start it cold, "Ready for Sonnet" when it could not be cut small enough for Haiku.
    public const string Ready = "Ready";
    private static readonly Regex ReadyMark = new($@"^{Ready}\b(?: for (?<model>{string.Join('|', JobModels.Steps)})\b)?", RegexOptions.CultureInvariant);
    // What the clock's own note says, counted to know how often an item was started.
    public const string StartedByTheClock = "started on this by the clock on ";

    private const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex ItemName = new("^q-[0-9a-f]{4,32}$", RegexOptions.CultureInvariant);
    private static readonly Regex Careful = new(@"\bsign(?:s|ed|ing)?[- ]?ins?\b|\bpermissions?\b|\broles?\b|\bdelet|\berase|\bpurge|\bgateway\b|\bsecurity\b|\bsecrets?\b|\bkey vault\b", Plain);
    // The one opening of a finished change's question, so its words begin with what a yes does.
    private static readonly Regex OpensGoingLive = new(@"^If you say yes, pull request #?[1-9][0-9]{0,5} goes live\b", RegexOptions.CultureInvariant);
    private static readonly Regex LetsSomebodyIn = new(@"\baccess\b|\blet(?:s|ting)?\b[^.\r\n]{0,40}\bin\b|\bshar(?:e|es|ed|ing)\b|\binvit(?:e|es|ed|ing)\b|\brights\b", Plain);
    private static readonly Regex Sniffed = new(@"^[\W_]*Sniffed by:? +(?!(?:Developer|Tester|Worker) [0-9])\p{L}[^:\r\n]*: *yes\b", RegexOptions.Multiline | Plain);
    private static readonly Regex StartNote = new($"{Regex.Escape(StartedByTheClock)}(?<model>[A-Za-z]+)", RegexOptions.CultureInvariant);
    private static readonly Regex Urgent = new("^(?:.*-)?(?:security|errors?|stabilization|scheduled-jobs|hearth)(?:-.*)?$", RegexOptions.CultureInvariant);

    public static bool IsCareful(string words) => Careful.IsMatch(words);
    // Approve All, on the web page and the panel alike, says yes only to a finished change going live, whose words open by saying so; any
    // other question, or one that lets somebody in, waits for its own press.
    public static bool IsInApproveAll(string question, string words)
        => OpensGoingLive.IsMatch(words) && ApprovedChanges.Named(words).Count == 1 && !IsCareful($"{question}\n{words}") && !LetsSomebodyIn.IsMatch($"{question}\n{words}");

    public static IReadOnlyList<OpenChange> Finished(IReadOnlyList<OpenChange> changes)
        => changes.Where(change => change.State.Contains(Bottlenecks.Passed, StringComparison.Ordinal) && !change.State.Contains(Bottlenecks.Draft, StringComparison.Ordinal)).ToList();

    // The next developer to start, or null with why there is none. recent holds the items and names started moments ago, whose claims may not show yet.
    public static (WorkStart? Start, string Why) Developer(IReadOnlyList<QueueItem> latest, IReadOnlyList<OpenChange> changes, IReadOnlyCollection<string> recent, IReadOnlyCollection<string> tasks, DateTimeOffset now)
    {
        bool Fresh(QueueItem item) => now - item.SavedAt < TimeSpan.FromHours(QueueTable.ClaimHours);
        var claimed = latest.Where(item => !QueueTable.IsSettled(item.Status) && item.Recurrence.Length == 0 && QueueTable.IsInFlight(item.Progress)).ToList();
        var busy = claimed.Where(Fresh).Select(item => item.Owner).Concat(recent).Where(IsDeveloper).ToHashSet(StringComparer.Ordinal);
        if (busy.Count >= MostAtWork)
            return (null, string.Create(CultureInfo.InvariantCulture, $"{busy.Count} developers are at work"));
        string? name = Enumerable.Range(1, Names).Select(number => string.Create(CultureInfo.InvariantCulture, $"Developer {number}")).FirstOrDefault(each => !busy.Contains(each));
        if (name is null)
            return (null, "every developer's name is in use");

        // A claim nobody has written on for as long as a claim holds is anybody's to take over, so it is read as if it were ready.
        var abandoned = claimed.Where(item => !Fresh(item) && IsDeveloper(item.Owner)).Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal);
        bool crowded = Finished(changes).Count > MostFinishedWaiting;
        string why = "nothing is ready";
        foreach (var item in QueueTable.Next(latest.Select(item => abandoned.Contains(item.ItemId) ? item with { Progress = Ready } : item).ToList(), int.MaxValue))
        {
            if (!(item.Owner == QueueTable.Eve || IsDeveloper(item.Owner)) || !IsReady(item) || recent.Contains(item.ItemId) || !ItemName.IsMatch(item.ItemId))
                continue;
            if (crowded && !Urgent.IsMatch(item.Subject))
            {
                why = "finished changes wait to go live, so only urgent work starts";
                continue;
            }
            if (ModelFor(item) is not { } model)
            {
                why = $"{item.ItemId} was started twice on every model";
                continue;
            }
            // Never sent to a lesser model for want of the right one's task.
            if (!tasks.Contains(model))
            {
                why = $"{item.ItemId} wants {model}, which has no task to start or is resting";
                continue;
            }
            return (new WorkStart(model, item.ItemId, $"Take queue item {item.ItemId} as {name}, on {model}.") { ItemId = item.ItemId, Name = name }, "");
        }
        return (null, why);
    }

    // Marked ready and holding a yes, or approved and never started; anything else a Progress says is where the work stands, so an item given back is not
    // started again until somebody marks it.
    public static bool IsReady(QueueItem item)
        => item.Progress.Trim() is var progress && (progress.Length == 0 ? item.Approved : ReadyMark.IsMatch(progress) && HoldsAYes(item));

    // The owner's approval, or a line where eve or a manager says yes, it is worth doing, since the mark alone is anybody's to write and a developer builds no
    // idea of its own.
    public static bool HoldsAYes(QueueItem item) => item.Approved || Sniffed.IsMatch(item.Comment);

    // Haiku, or the model its mark names, and one step dearer for every two starts it has had, or null when they are all used up. By count alone, and never
    // by what the work is: decision-jobs-start-on-sonnet-and-earn-anything-dearer
    public static string? ModelFor(QueueItem item)
    {
        var starts = StartNote.Matches(item.Comment);
        // A claim wipes the mark, so an item given back or abandoned begins where its first start did.
        string named = ReadyMark.Match(item.Progress.Trim()).Groups["model"].Value is { Length: > 0 } marked ? marked : starts.FirstOrDefault()?.Groups["model"].Value ?? "";
        return JobModels.Above(named.Length > 0 ? named : JobModels.Steps[0], starts.Count / JobModels.FailuresOnAStep);
    }

    // What a peer review reads next: up to five finished changes together, one for the locks alone, none twice for the same build. One already in line has
    // eve's yes, so it is past reviewing.
    public static WorkStart? Review(IReadOnlyList<OpenChange> changes, IReadOnlyCollection<string> given, DateTimeOffset now)
    {
        var waiting = Finished(changes).Where(change => !change.State.Contains(Bottlenecks.InLine, StringComparison.Ordinal) && !given.Contains(Named(change)))
            .OrderBy(change => change.Since).ThenBy(change => change.Number).ToList();
        if (waiting.Count == 0 || (waiting.Count < ChangesAReview && now - waiting[0].Since < ReviewMayWait))
            return null;
        var read = IsCareful(waiting[0].Title) ? [waiting[0]] : waiting.Where(change => !IsCareful(change.Title)).Take(ChangesAReview).ToList();
        // Numbers alone: a title is anybody's words, and these reach a run that can write.
        string numbers = string.Join(", ", read.Select(change => string.Create(CultureInfo.InvariantCulture, $"#{change.Number}")));
        return new WorkStart(PeerReview, numbers, $"Peer review: read {numbers}.") { Changes = read.Select(Named).ToList() };
    }

    public static string Named(OpenChange change) => string.Create(CultureInfo.InvariantCulture, $"#{change.Number} {change.Title}");

    private static bool IsDeveloper(string name) => AgentNames.IsNumbered(name) && name.StartsWith("Developer ", StringComparison.Ordinal);
}
