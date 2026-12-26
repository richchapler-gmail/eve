using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// One error as Logs holds it: when, its Type, what wrote it and its message.
public sealed record ErrorRow(DateTimeOffset Timestamp, string Type, string Source, string Message);

// Data Explorer answered a status a later ask may not get, so a caller can wait it out; still the refusal every other caller catches.
public sealed class DataExplorerUnavailableException(string message) : InvalidOperationException(message);

// MCP tool: run by Data Factory's errors pipeline every quarter hour and by the Logs page's Test box: triage_errors reads Logs' ERROR rows, the jobs that left no row and a memory search grown slow, and puts each cause on one "Error in"
// queue item at the top of Priority, so a developer takes it first and an error is handled, not only written down.
public static class ErrorTriage
{
    public const string FunctionName = "triage_errors";
    public const string Subject = "errors";
    public const string TitlePrefix = "Error in ";
    public const string SavedBy = "eve";

    // Sent by the errors pipeline's second call, after it restarted a function app that did not answer: why the first call failed.
    public const string RestartedAfterField = "restartedAfter";
    public const string RestartType = LogTypes.Function;

    // Sent by the errors pipeline for each scheduled run that failed again after its rerun: the pipeline's name and the run's own message.
    public const string FailedRerunField = "failedRerun";
    public const string FailedRerunReasonField = "failedRerunReason";
    public const string FailedRerunType = LogTypes.Scheduled;

    // How enrich_prompt's row opens, and how it ends for an empty prompt, which is no failure.
    public const string PackedPromptRow = "Packed a prompt";
    public const string NothingToPack = "An empty prompt has nothing to pack.";
    public const string RestartSource = "pipeline_errors";
    private const string RestartedOpening = "Restarted: triage_errors did not answer";

    // Data Explorer waking or busy is waited out and asked again here, so the call still answers and the pipeline restarts only a function app that did not.
    public const string WaitingOnDataExplorer = "Data Explorer";
    public static readonly TimeSpan DataExplorerWait = TimeSpan.FromSeconds(30);

    public static bool DataExplorerNotAnswering(Exception failure)
        => failure is TimeoutException or HttpRequestException or DataExplorerUnavailableException;

    // Read back this far each run, so a run missed by a paused trigger still sees what it missed; a cause's last seen keeps a row from counting twice.
    public static readonly TimeSpan Window = TimeSpan.FromHours(2);
    public const int MostRows = 1000;
    private const int MostCauseLength = 120;

    private static readonly Regex GuidPattern = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);
    private static readonly Regex Number = new(@"\d+(\.\d+)?", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex LastSeen = new(@"last seen (?<when>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z)", RegexOptions.Compiled);
    private static readonly Regex NotAttemptedBehind = new(@"Not attempted: (.+ failed|waiting on .+)\s*$", RegexOptions.Compiled);

    // A deploy row not attempted because a row it needs failed is that failure again, which has its own row; one failed schema once put 56 items on the queue.
    public static bool FollowsAnotherFailure(ErrorRow row) => NotAttemptedBehind.IsMatch(row.Message.Split('\n')[0]);

    public static string Query(DateTimeOffset now)
        => string.Join("\n",
            $"{EveTables.Logs}",
            $"| where Timestamp > {KustoText.Time(now - Window - StopReach)}",
            // A prompt answered without its memory is a WARN, since the chat still answered; it is a cause all the same, and an empty prompt is not.
            $"| where tolower(Level) == 'error' or (tolower(Level) == 'warn' and Message startswith {KustoText.Quote(PackedPromptRow)} and Message !endswith {KustoText.Quote(NothingToPack)})",
            $"| where Type != {KustoText.Quote(FunctionName)}",
            "| project Timestamp, Type, Source, Message",
            "| order by Timestamp asc",
            $"| take {MostRows}");

    // The restart as an error row, so it is a cause on the queue like any other and counted when it happens again; none when the body names none.
    public static ErrorRow? Restart(JsonObject? body, DateTimeOffset now)
        => body?[RestartedAfterField]?.GetValueKind() == System.Text.Json.JsonValueKind.String && body[RestartedAfterField]!.GetValue<string>() is { } reason
            ? new ErrorRow(now, RestartType, RestartSource, $"{RestartedOpening}: {(reason.Trim().Length > 0 ? reason.Trim() : "no reason given")}")
            : null;

    // A scheduled run that failed again after its rerun, as one error row; none when the body names no pipeline.
    public static ErrorRow? FailedRerun(JsonObject? body, DateTimeOffset now)
        => TextOf(body, FailedRerunField) is { Length: > 0 } pipeline
            ? new ErrorRow(now, FailedRerunType, pipeline, $"{pipeline} failed twice: {(TextOf(body, FailedRerunReasonField) is { Length: > 0 } reason ? reason : "no reason given")}")
            : null;

    // An error row as Logs takes it, so what only the pipeline knew is read back by every quarter hour's own call for two hours.
    public static LogCapture LogRow(ErrorRow row)
        => new(Guid.NewGuid().ToString("N"), row.Timestamp, row.Type, string.Empty, string.Empty, LogLevels.Error, string.Empty, string.Empty,
            row.Message, string.Empty, 0, string.Empty, string.Empty, row.Source);

    private static string? TextOf(JsonObject? body, string field)
        => body?[field]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? body[field]!.GetValue<string>().Trim() : null;

    public static IReadOnlyList<ErrorRow> Read(IReadOnlyList<KustoRow> rows)
        => rows.Where(row => row.Time("Timestamp") is not null)
            .Select(row => new ErrorRow(row.Time("Timestamp")!.Value, row.Text("Type") ?? "", row.Text("Source") ?? "", row.Text("Message") ?? ""))
            .ToList();

    // A cause is the message's first line with every id and number made #, so the same failure on another turn or count is the same cause.
    public static string Cause(string message)
    {
        string first = (message ?? "").Split('\n')[0].Trim().TrimEnd('{', ':', ' ');
        string plain = Spaces.Replace(Number.Replace(GuidPattern.Replace(first, "#"), "#"), " ").Trim();
        return plain.Length <= MostCauseLength ? plain : plain[..MostCauseLength].TrimEnd();
    }

    public static string Title(ErrorRow row) => $"{TitlePrefix}{(row.Type.Length > 0 ? row.Type : "eve")}: {Cause(row.Message)}";

    // A stopped cluster fails every caller at once, first as timeouts while it stops and then as a host that does not resolve; all of it is one cause.
    // platform-the-tenant-stops-the-cluster-every-morning
    public const string DataExplorerStoppedTitle = TitlePrefix + "Data Explorer: stopped";
    public static readonly TimeSpan StopReach = TimeSpan.FromMinutes(10);
    private const string DataExplorerTimeout = "Azure Data Explorer did not answer within";

    // The only failures that go ahead of everything: nothing can be read or written while Data Explorer is stopped, and nothing answers while the function app
    // does not. Every other one is work, and goes with the priority it holds up.
    public static bool StopsEve(QueueItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Subject == Subject && CauseOf(item) is { } cause
            && (cause == DataExplorerStoppedTitle || cause.StartsWith($"{TitlePrefix}{RestartType}: {RestartedOpening}", StringComparison.Ordinal));
    }

    // Each row's title. Calls run side by side, so a timeout is counted with a stop it was logged just before or just after; ten minutes and no more,
    // so a cluster that is only slow keeps a cause of its own.
    public static Func<ErrorRow, string> Titles(IReadOnlyList<ErrorRow> rows)
    {
        var stops = rows.Where(MetTheStop).Select(row => row.Timestamp).ToList();
        return row => row.Message.StartsWith(SlowSearchOpening, StringComparison.Ordinal) ? SlowSearchTitle
            : MetTheStop(row)
                      || (row.Message.Contains(DataExplorerTimeout, StringComparison.Ordinal) && stops.Any(stop => (stop - row.Timestamp).Duration() <= StopReach))
            ? DataExplorerStoppedTitle
            : Title(row);
    }

    public static bool MetTheStop(ErrorRow row)
        => maas.Diagnostics.DataExplorerStoppedFailure.MessageMatches(row.Message) || maas.Diagnostics.DataExplorerStoppedFailure.NamesStop(row.Message);

    // The search of memory slowed for eleven hours before Data Explorer stopped it, and only failures were read; a search that is only slow is a cause too.
    public const string SlowSearchOpening = "My memory search is slow";
    public const string SlowSearchTitle = TitlePrefix + "my memory search: slow, and slower may stop it";
    public const string SearchStep = "query chunks";
    // A prompt that names nothing remembered skips most of the search and answers under the first figure, so it is left out or it hides the slow ones.
    public const int SearchedMilliseconds = 700;
    public const int SlowMilliseconds = 2000;
    public const int FewestSearches = 5;
    private static readonly Regex SearchTime = new($@"\b{SearchStep} (?<ms>\d+) ms", RegexOptions.Compiled);

    public static string SearchTimesQuery(DateTimeOffset now)
        => string.Join("\n",
            $"{EveTables.Logs}",
            $"| where Timestamp > {KustoText.Time(now - Window)}",
            $"| where Message startswith {KustoText.Quote(PackedPromptRow)} and Message contains {KustoText.Quote(SearchStep)}",
            "| project Timestamp, Type, Source, Message",
            "| order by Timestamp desc",
            $"| take {MostRows}");

    // One row when the middle search is slow. Dated to the two hours its newest slow search fell in, so it counts once in each and an item set Done
    // is not reopened by searches from before its fix.
    public static ErrorRow? SlowSearch(IReadOnlyList<ErrorRow> packed)
    {
        var searches = packed.Select(row => (Row: row, Found: SearchTime.Match(row.Message))).Where(each => each.Found.Success)
            .Select(each => (each.Row, Ms: int.Parse(each.Found.Groups["ms"].Value, CultureInfo.InvariantCulture)))
            .Where(each => each.Ms > SearchedMilliseconds).OrderBy(each => each.Ms).ToList();
        if (searches.Count < FewestSearches || searches[searches.Count / 2].Ms <= SlowMilliseconds)
            return null;
        var newest = searches.Where(each => each.Ms > SlowMilliseconds).MaxBy(each => each.Row.Timestamp).Row;
        return new ErrorRow(new DateTimeOffset(newest.Timestamp.UtcTicks - newest.Timestamp.UtcTicks % Window.Ticks, TimeSpan.Zero), newest.Type, newest.Source,
            $"{SlowSearchOpening}: {searches.Count} searches in two hours, the middle one {searches[searches.Count / 2].Ms} ms and the slowest {searches[^1].Ms} ms, where {SlowMilliseconds} ms is slow");
    }

    // The count's own line and the cause's, found wherever they stand in the description, so a developer's words above and below them are kept.
    private const string CountOpening = "Logs' ERROR rows of this cause, seen ";
    private const string CauseOpening = "Cause: ";
    private static readonly Regex CountLine = new($"^{CountOpening}.*$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex CauseLine = new($"^{CauseOpening}(?<cause>{TitlePrefix}.*)$", RegexOptions.Compiled | RegexOptions.Multiline);

    // The cause an item counts: its Cause line, so a clearer title keeps its place, or its title when it was made before the line was written.
    public static string? CauseOf(QueueItem item)
        => CauseLine.Match(item.Description) is { Success: true } found ? found.Groups["cause"].Value.Trim()
            : item.Title.StartsWith(TitlePrefix, StringComparison.Ordinal) ? item.Title : null;

    private static readonly Regex ItemId = new(@"\bq-[0-9a-f]{10}\b", RegexOptions.Compiled);

    // Settled, or Waiting only for proof. One Waiting on an item still open stays, or one cause is handed to two developers; Blocked is the owner's to end.
    private static bool ThoughtMended(QueueItem item, IReadOnlySet<string> open)
        => QueueTable.IsSettled(item.Status)
           || (item.Status == "Waiting" && !item.WaitsOnIds.Concat(ItemId.Matches(item.WaitingOn).Select(named => named.Value)).Any(open.Contains));

    private static string CountedIn(QueueItem item)
        => CountLine.Match(item.Description) is { Success: true } found ? found.Value : item.Description;

    // When the item last counted a row, from its description, or when it was saved if the description does not say.
    public static DateTimeOffset LastSeenOf(QueueItem item)
        => LastSeen.Match(CountedIn(item)) is { Success: true } found
           && DateTimeOffset.TryParse(found.Groups["when"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            ? when
            : item.SavedAt;

    // Each cause with rows its item has not counted yet becomes one change: a new item at the top of Priority, an open one counted again,
    // or a mended one reopened at the top, since the error came back.
    // The rows just before the window name a stop its last timeouts belong to, and are never counted, or each night's stop is filed again two hours later.
    public static IReadOnlyList<JsonObject> Changes(IReadOnlyList<ErrorRow> rows, IReadOnlyList<QueueItem> latest, DateTimeOffset now, IReadOnlyList<ErrorRow>? justBefore = null)
    {
        rows = rows.Where(row => !FollowsAnotherFailure(row)).ToList();
        // Two items may name one cause, as a retitled one and its double did; the newest open one counts it.
        var byCause = latest.Where(item => item.Subject == Subject && CauseOf(item) is not null)
            .GroupBy(item => CauseOf(item)!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(item => QueueTable.IsSettled(item.Status)).ThenByDescending(item => item.SavedAt).First(), StringComparer.Ordinal);
        double top = latest.Where(item => item.Status is not ("Done" or "Dropped") && item.Recurrence.Length == 0)
            .Select(item => item.Priority).DefaultIfEmpty(0).Min() - 0.001;

        var open = latest.Where(item => !QueueTable.IsSettled(item.Status)).Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal);

        var changes = new List<JsonObject>();
        foreach (var cause in rows.GroupBy(Titles([.. justBefore ?? [], .. rows]), StringComparer.Ordinal))
        {
            byCause.TryGetValue(cause.Key, out var item);
            // Last seen is written to the second, so a row is compared to the second too, or the row it was stamped from counts again every run.
            var unseen = cause.Where(row => item is null || ToTheSecond(row.Timestamp) > LastSeenOf(item)).OrderBy(row => row.Timestamp).ToList();
            if (unseen.Count == 0)
                continue;

            int before = item is null ? 0 : CountOf(item);
            var last = unseen[^1];
            string sources = string.Join(", ", unseen.Select(row => row.Source).Where(source => source.Length > 0).Distinct(StringComparer.Ordinal).Take(3));
            var change = new JsonObject
            {
                ["description"] = Describe(item?.Description ?? "", cause.Key, before + unseen.Count, item is null ? unseen[0].Timestamp : FirstSeenOf(item) ?? unseen[0].Timestamp, last, sources),
                // Added on an open item, since the notes of whoever is working on it are there.
                [item is null ? "comment" : "addComment"] = $"{FunctionName}: {unseen.Count} more since {Stamp(item is null ? unseen[0].Timestamp : LastSeenOf(item))}, last {Stamp(last.Timestamp)}{(sources.Length > 0 ? ", from " + sources : "")}",
            };
            if (item is null)
            {
                change["title"] = cause.Key;
                change["subject"] = Subject;
                change["priority"] = top;
            }
            else
            {
                change["itemId"] = item.ItemId;
                if (ThoughtMended(item, open))
                {
                    change["status"] = "Open";
                    change["waitingOn"] = "";
                    change["priority"] = top;
                    change["progress"] = "";
                }
            }
            changes.Add(change);
        }
        return changes;
    }

    private static readonly Regex CountPattern = new(@"seen (?<count>\d+) times?", RegexOptions.Compiled);
    private static readonly Regex FirstSeen = new(@"first seen (?<when>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z)", RegexOptions.Compiled);

    private static int CountOf(QueueItem item)
        => CountPattern.Match(CountedIn(item)) is { Success: true } found && int.TryParse(found.Groups["count"].Value, CultureInfo.InvariantCulture, out int count) ? count : 0;

    private static DateTimeOffset? FirstSeenOf(QueueItem item)
        => FirstSeen.Match(CountedIn(item)) is { Success: true } found
           && DateTimeOffset.TryParse(found.Groups["when"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) ? when : null;

    private static string Describe(string standing, string cause, int count, DateTimeOffset first, ErrorRow last, string sources)
    {
        string counted = $"{CountOpening}{count} {(count == 1 ? "time" : "times")}, first seen {Stamp(first)}, last seen {Stamp(last.Timestamp)}"
           + $"{(sources.Length > 0 ? ", from " + sources : "")}. The latest reads: {First(last.Message)}. Fix the cause, then set this item Done; if it comes back, triage_errors reopens it.";
        // Replaced by a function, since a message may hold a $ that a replacement text would read as a group.
        string described = CountLine.IsMatch(standing) ? CountLine.Replace(standing, _ => counted, 1) : $"{standing.TrimEnd()}\n\n{counted}".TrimStart();
        return CauseLine.IsMatch(described) ? described : CountLine.Replace(described, found => $"{found.Value}\n{CauseOpening}{cause}", 1);
    }

    private static string First(string message)
    {
        string line = (message ?? "").Split('\n')[0].Trim();
        return line.Length <= 300 ? line : line[..300];
    }

    private static DateTimeOffset ToTheSecond(DateTimeOffset when) => new(when.Ticks - when.Ticks % TimeSpan.TicksPerSecond, when.Offset);

    private static string Stamp(DateTimeOffset when) => when.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}

// triage_errors' run: Logs' ERROR rows in the window, the scheduled jobs that wrote nothing, how long memory searches took, and the errors items' latest rows read, each change appended as a new row of its item.
public sealed class TriageErrors
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task> _command;
    private readonly Func<IReadOnlyList<LogCapture>, CancellationToken, Task> _writeLogs;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<CancellationToken, Task<(IReadOnlyList<JobRun> Runs, string? Error)>>? _readRuns;

    public TriageErrors(
        Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task> command,
        Func<IReadOnlyList<LogCapture>, CancellationToken, Task> writeLogs, Func<DateTimeOffset>? now = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<CancellationToken, Task<(IReadOnlyList<JobRun> Runs, string? Error)>>? readRuns = null)
    {
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _command = command ?? throw new ArgumentNullException(nameof(command));
        _writeLogs = writeLogs ?? throw new ArgumentNullException(nameof(writeLogs));
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? (static (wait, token) => Task.Delay(wait, token));
        _readRuns = readRuns;
    }

    // What the body tells goes to Logs first, by Event Hub, which holds it while Data Explorer is stopped or busy; the next quarter hour's read files it.
    // Then one more ask after a wait when Data Explorer does not answer, and an answer that says so.
    public async Task<JsonNode?> RunAsync(JsonObject body, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _now();
        var failedRerun = ErrorTriage.FailedRerun(body, now);
        var told = new[] { failedRerun, ErrorTriage.Restart(body, now) }.OfType<ErrorRow>().ToList();
        // Only the quarter hour's own call looks: one that tells of a restart or a failed rerun is a step of a run that already did.
        if (told.Count == 0 && _readRuns is not null && await LookFirst.StoppedByAsync(body, _readRuns, _now, StuckAsync, cancellationToken).ConfigureAwait(false) is { } stopped)
            return new JsonObject { ["read"] = 0, ["changed"] = 0, ["message"] = stopped };

        Task StuckAsync(string message, CancellationToken token)
            => _writeLogs([ErrorTriage.LogRow(new ErrorRow(now, QuietJobs.LogsType, ErrorTriage.FunctionName, message))], token);
        if (told.Count > 0 && await WroteToLogsAsync(told, cancellationToken).ConfigureAwait(false))
            told.Clear();

        // A failed rerun's call runs beside the quarter hour's own, which reads Logs; reading them here too would count each cause twice.
        bool readLogs = failedRerun is null;
        if (!readLogs && told.Count == 0)
            return new JsonObject { ["read"] = 0, ["changed"] = 0, ["message"] = $"Errors: {failedRerun!.Source} failed twice, written to Logs" };

        try
        {
            return await TriageAsync(readLogs, told, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (ErrorTriage.DataExplorerNotAnswering(failure))
        {
        }

        await _delay(ErrorTriage.DataExplorerWait, cancellationToken).ConfigureAwait(false);
        try
        {
            return await TriageAsync(readLogs, told, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (ErrorTriage.DataExplorerNotAnswering(failure))
        {
            return new JsonObject
            {
                ["read"] = 0,
                ["changed"] = 0,
                ["waitingOn"] = ErrorTriage.WaitingOnDataExplorer,
                ["reason"] = failure.Message,
                ["message"] = "Errors pending Data Explorer",
            };
        }
    }

    // The scheduled jobs that ran and left no line, those that never started, and a stopped clock. Filed at once and never written to Logs, which is what may not be working;
    // runs that cannot be read are an error of their own, or this would fall silent too.
    private async Task<(IReadOnlyList<ErrorRow> Rows, int ScheduledRuns)> SilentJobsAsync(IReadOnlyList<ErrorRow> errors, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (_readRuns is null)
            return ([], 0);
        IReadOnlyList<JobRun> runs = [];
        string? error;
        try
        {
            (runs, error) = await _readRuns(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            // Never thrown on, or a factory that cannot be read would have the errors go untriaged and the function app restarted.
            error = failure.Message;
        }
        if (error is not null)
            return ([new ErrorRow(now, QuietJobs.LogsType, ErrorTriage.FunctionName, $"{QuietJobs.NotRead}\n{error}")], 0);
        if (runs.Count == 0)
            return ([], 0);
        var lines = ErrorTriage.Read(await _query(QuietJobs.LinesQuery(now), cancellationToken).ConfigureAwait(false));
        return ([.. QuietJobs.Stops(runs, now), .. QuietJobs.Unstarted(runs, now), .. QuietJobs.Silent(runs, lines, errors, now)], runs.Count(run => run.Scheduled));
    }

    // False when Event Hub refused the rows, so they are put on the queue directly instead of being lost.
    private async Task<bool> WroteToLogsAsync(IReadOnlyList<ErrorRow> rows, CancellationToken cancellationToken)
    {
        try
        {
            await _writeLogs(rows.Select(ErrorTriage.LogRow).ToList(), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task<JsonNode?> TriageAsync(bool readLogs, IReadOnlyList<ErrorRow> unwritten, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _now();
        IReadOnlyList<ErrorRow> read = readLogs ? ErrorTriage.Read(await _query(ErrorTriage.Query(now), cancellationToken).ConfigureAwait(false)) : [];
        var justBefore = read.Where(row => row.Timestamp <= now - ErrorTriage.Window).ToList();
        IReadOnlyList<ErrorRow> rows = [.. read.Where(row => row.Timestamp > now - ErrorTriage.Window), .. unwritten];
        // Told in the answer, since none on an eve that runs schedules would mean a job that never starts goes unseen.
        int scheduledRuns = 0;
        if (readLogs)
        {
            (var silent, scheduledRuns) = await SilentJobsAsync(rows, now, cancellationToken).ConfigureAwait(false);
            rows = [.. rows, .. silent];
            if (ErrorTriage.SlowSearch(ErrorTriage.Read(await _query(ErrorTriage.SearchTimesQuery(now), cancellationToken).ConfigureAwait(false))) is { } slow)
                rows = [.. rows, slow];
        }
        if (rows.Count == 0)
            return new JsonObject { ["read"] = 0, ["changed"] = 0, ["scheduledRuns"] = scheduledRuns, ["message"] = "Errors: none in the last two hours" };

        var latest = QueueTable.Read(await _query(QueueTable.LatestQuery(null, null, null), cancellationToken).ConfigureAwait(false));
        var items = new List<QueueItem>();
        foreach (var change in ErrorTriage.Changes(rows, latest, now, justBefore))
        {
            var before = change["itemId"]?.ToString() is { } id ? latest.First(item => item.ItemId == id) : null;
            var (item, _) = QueueTable.Change(change, before, ErrorTriage.SavedBy, now, () => "q-" + Guid.NewGuid().ToString("N")[..10]);
            if (item is not null)
                items.Add(item);
        }
        if (items.Count > 0)
            await _command(QueueTable.AppendCommand(items), cancellationToken).ConfigureAwait(false);

        return new JsonObject
        {
            ["read"] = rows.Count,
            ["changed"] = items.Count,
            ["scheduledRuns"] = scheduledRuns,
            ["items"] = new JsonArray(items.Select(item => (JsonNode)new JsonObject { ["itemId"] = item.ItemId, ["title"] = item.Title, ["status"] = item.Status }).ToArray()),
            ["message"] = items.Count == 0 ? $"Errors: {rows.Count} read, every one already counted" : $"Errors: {rows.Count} read, {items.Count} causes on the queue",
        };
    }
}
