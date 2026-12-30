using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System;
using Xunit;
using maas.Data;
using maas.Diagnostics;
using maas;

namespace maas.Tests;

// Each test names the regression it fails on; the table name, query text and failure string live outside MainWindow so they can be reached here.
// A failed read must not look like an empty one: decision-a-failed-read-is-not-an-empty-result.
public sealed class LogsTabTests
{
    // Fails if the short line grows long enough that the footer trims it; what the tab hides follows it on the footer line.
    [Fact]
    public void TheHeaderLineIsShortEnoughToLeaveTheButtonsOnScreen()
    {
        string line = LogQuery.StatusLine("Data Explorer", DateTimeOffset.UnixEpoch.AddHours(9));

        Assert.DoesNotContain("\n", line, StringComparison.Ordinal);
        Assert.True(line.Length <= 40, $"The header line is {line.Length} characters: \"{line}\".");
        Assert.StartsWith("Data Explorer, read ", line, StringComparison.Ordinal);
    }

    // The footer says where the page was read and when, and no sentence about what it leaves out.
    [Fact]
    public void TheFooterLineIsWhereAndWhenAlone()
    {
        var readAt = DateTimeOffset.UnixEpoch.AddHours(9);

        Assert.Equal(LogQuery.StatusLine("Data Explorer", readAt) + ".", LogQuery.FooterLine("Data Explorer", readAt));
    }

    // A healthy system writes nothing to Logs for hours, so silence is not the alarm; a row handed to the sink that never came back confirmed is.
    // decision-what-a-log-row-must-and-must-not-say
    [Fact]
    public void AQuietLogIsAWorkingLogAndSaysSo()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(9);

        var health = LogSinkHealth.Of(
            hasSink: true,
            lastConfirmedWrite: null,
            oldestUnconfirmed: null,
            lastFailure: null,
            now: now);

        Assert.Equal(LogSinkState.Quiet, health.State);
        Assert.True(health.IsHealthy);
    }

    // A stopped cluster's host does not resolve; the footer waits for it, the same reading every page gives it.
    [Fact]
    public void AFailedSendToAStoppedClusterSaysLogsAreHeldWhileItStarts()
    {
        var stopped = new System.Net.Http.HttpRequestException("No such host is known. (evedec.westus3.kusto.windows.net:443)");
        var health = LogSinkHealth.Of(true, null, null, stopped, DateTimeOffset.UnixEpoch);

        Assert.Equal(LogSinkHealth.WaitingForDataExplorerLine, LogSinkHealth.FooterLine("Azure Data Explorer", stopped, health));
    }

    // The status bar is one line: a failure shows while it is news and then clears, and the sink's trouble rides beside whatever else is said.
    [Fact]
    public void TheFooterIsOneLineAndAFailureClearsOnceItIsOld()
    {
        var at = DateTimeOffset.UnixEpoch;
        const string failure = "Deploy: Live deployment values not refreshed in 15 seconds; showing the last values read.";

        Assert.Equal(failure, FooterStatus.Line([], failure, at, null, at.AddSeconds(30)));
        Assert.Equal(string.Empty, FooterStatus.Line([], failure, at, null, at + FooterStatus.FailureShownFor));
        Assert.Equal("Chat: Preparing | " + LogSinkHealth.WaitingForDataExplorerLine,
            FooterStatus.Line(["Chat: Preparing"], null, null, LogSinkHealth.WaitingForDataExplorerLine, at));
        Assert.Equal(LogSinkHealth.WaitingForDataExplorerLine, FooterStatus.Line([], null, null, LogSinkHealth.WaitingForDataExplorerLine, at));
    }

    // The one bar: moving until something says how far along it is, then filled to that, and gone when the last activity ends. Its line is the activity
    // alone, and the page's line is not said twice while the status line carries the same words.
    [Theory]
    [InlineData("All tests pass: 2,705 of 2,705.", "All tests pass: 2,705 of 2,705.", "")] // the verdict while it is news
    [InlineData("All tests pass: 2,705 of 2,705.", "", "All tests pass: 2,705 of 2,705.")] // the verdict once the news fades
    [InlineData("1–50 of 2,705", "Building eve-tests: elapsed 1:17", "1–50 of 2,705")] // a page line beside other news
    public void ThePagesLineIsNotSaidTwice(string pageLine, string statusLine, string shown)
        => Assert.Equal(shown, FooterStatus.PageLineShown(pageLine, statusLine));

    // The footer is one left-aligned line, the run's news first and the page's own line after it.
    [Theory]
    [InlineData("Building eve-tests: elapsed 1:17", "1–50 of 2,705", "Building eve-tests: elapsed 1:17 | 1–50 of 2,705")] // both, the run's first
    [InlineData("", "1–50 of 2,705", "1–50 of 2,705")] // nothing running, the page's line alone
    [InlineData("Reading older Logs", "", "Reading older Logs")] // a page with nothing to count
    [InlineData("All tests pass: 2,705 of 2,705.", "All tests pass: 2,705 of 2,705.", "All tests pass: 2,705 of 2,705.")] // the same words said once
    public void TheFooterSaysTheRunThenThePageOnOneLine(string statusLine, string pageLine, string shown)
        => Assert.Equal(shown, FooterStatus.Combined(statusLine, pageLine));

    // A table's footer sets its facts apart as the status line does, an absent fact left out rather than shown as an empty part.
    [Fact]
    public void ATableFootersFactsAreSetApartAndAnAbsentOneIsLeftOut()
        => Assert.Equal("2,765 texts | Last updated 10:58:26", FooterStatus.Join("2,765 texts", null, "  ", " Last updated 10:58:26 "));

    // The footer's bar shows while work runs and fills only to a fraction it was given, so it never claims progress it cannot measure.
    [Fact]
    public void TheFootersBarShowsWhileAnythingRunsAndFillsOnlyWhenTold()
    {
        var at = DateTimeOffset.UnixEpoch;
        var progress = new FooterProgress();
        Assert.False(progress.BarShown);

        int reading = progress.Begin("Tagging with fnParse in Data Explorer.");
        Assert.True(progress.BarShown);
        Assert.True(progress.BarMoving);
        Assert.Equal("Tagging with fnParse in Data Explorer.", progress.Line(at));

        progress.Fraction = 0.25;
        Assert.False(progress.BarMoving);
        Assert.Equal(25, progress.BarPercent);

        progress.Update(reading, "3 of 12 read.");
        Assert.Equal("3 of 12 read.", progress.Line(at));

        progress.Complete(reading);
        Assert.False(progress.BarShown);
        Assert.Equal(string.Empty, progress.Line(at));
    }

    // A failure ends its activity and is said in its place while it is news.
    [Fact]
    public void AFailedActivityLeavesTheBarAndSaysWhyOnTheLine()
    {
        var at = DateTimeOffset.UnixEpoch;
        var progress = new FooterProgress();
        int packing = progress.Begin("Packing with fnPack in Data Explorer.");

        progress.Fail(packing, "Packing: fnPack is not declared.", at);

        Assert.False(progress.IsRunning(packing));
        Assert.False(progress.BarShown);
        Assert.Equal("Packing: fnPack is not declared.", progress.Line(at.AddSeconds(5)));
        Assert.True(progress.FailureIsNews(at.AddSeconds(5)));
        Assert.False(progress.FailureIsNews(at + FooterStatus.FailureShownFor));
    }

    // The footer's colour: one row per state, and the two rankings, running over a failure and a failure over a result.
    [Theory]
    [InlineData("rest", FooterState.Resting)]
    [InlineData("running", FooterState.Running)]
    [InlineData("result", FooterState.Succeeded)]
    [InlineData("result gone stale", FooterState.Resting)]
    [InlineData("failure", FooterState.Failed)]
    [InlineData("log sink trouble", FooterState.Failed)]
    [InlineData("running over failure", FooterState.Running)]
    [InlineData("failure over result", FooterState.Failed)]
    public void TheFooterColourSaysItsState(string situation, FooterState expected)
    {
        var at = DateTimeOffset.UnixEpoch;
        var now = at.AddSeconds(5);
        var progress = new FooterProgress();
        switch (situation)
        {
            case "running": progress.Begin("Building."); break;
            case "result": progress.Report("Test: All tests pass.", at); break;
            case "result gone stale": progress.Report("Test: All tests pass.", at); now = at + FooterStatus.FailureShownFor; break;
            case "failure": progress.Fail(null, "Test: 1 failed.", at); break;
            case "log sink trouble": progress.LogSinkLine = "Logs are not reaching the Event Hub."; break;
            case "running over failure": progress.Fail(null, "Test: 1 failed.", at); progress.Begin("Building."); break;
            case "failure over result": progress.Report("Test: All tests pass.", at); progress.Fail(null, "Deploy: failed.", at); break;
        }

        Assert.Equal(expected, progress.State(now));
    }

    // A finished verdict is said while it is news and nothing runs; a new activity, or a failure that is news, takes the line from it.
    [Fact]
    public void AResultIsSaidOnlyWhileNothingRunsAndNoFailureIsNews()
    {
        var at = DateTimeOffset.UnixEpoch;
        var progress = new FooterProgress();
        progress.Report("Test: All tests pass: 2,637 of 2,637.", at);
        Assert.Equal("Test: All tests pass: 2,637 of 2,637.", progress.Line(at.AddSeconds(5)));
        Assert.Equal(string.Empty, progress.Line(at + FooterStatus.FailureShownFor));

        progress.Report("Test: All tests pass: 2,637 of 2,637.", at);
        progress.Fail(null, "Graph: Graph refresh failed.", at.AddSeconds(1));
        Assert.Equal("Graph: Graph refresh failed.", progress.Line(at.AddSeconds(5)));

        progress.Report("Test: Cancelled after 12 tests.", at);
        progress.Begin("Reading the lexicons' words.");
        Assert.Equal("Reading the lexicons' words.", progress.Line(at.AddSeconds(5)));
    }

    // Any other failure names the sink that is attached, not the one that was meant to be.
    [Fact]
    public void AnyOtherFailedSendNamesTheSinkActuallyAttached()
    {
        var refused = new UnauthorizedAccessException("'Send' claim(s) are required to perform this operation.");
        var health = LogSinkHealth.Of(true, null, null, refused, DateTimeOffset.UnixEpoch);

        string line = LogSinkHealth.FooterLine("Azure Data Explorer", refused, health);

        Assert.Equal($"Logs are not reaching Azure Data Explorer: {health.Line}", line);
    }

    // A line unconfirmed for longer than a turn makes the sink unhealthy, so lost log lines are noticed within a turn.
    [Fact]
    public void ALineWaitingLongerThanATurnIsNotHealthy()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(9);

        var health = LogSinkHealth.Of(
            hasSink: true,
            lastConfirmedWrite: now.AddMinutes(-20),
            oldestUnconfirmed: now - LogSinkHealth.LongerThanATurn - TimeSpan.FromSeconds(1),
            lastFailure: null,
            now: now);

        Assert.Equal(LogSinkState.Unconfirmed, health.State);
        Assert.False(health.IsHealthy);
    }

    // A line still in flight inside the window a turn takes is ordinary, not a fault.
    [Fact]
    public void ALineStillInFlightIsNotYetAFault()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(9);

        var health = LogSinkHealth.Of(
            hasSink: true,
            lastConfirmedWrite: now.AddMinutes(-20),
            oldestUnconfirmed: now - TimeSpan.FromSeconds(1),
            lastFailure: null,
            now: now);

        Assert.True(health.IsHealthy);
    }

    // A failure outranks everything: a sink that threw is the thing to say, not when it last worked.
    [Fact]
    public void AFailureOutranksTheRest()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(9);

        var health = LogSinkHealth.Of(
            hasSink: true,
            lastConfirmedWrite: now.AddSeconds(-5),
            oldestUnconfirmed: now.AddSeconds(-5),
            lastFailure: new InvalidOperationException("The SSL connection could not be established."),
            now: now);

        Assert.Equal(LogSinkState.Failed, health.State);
        Assert.False(health.IsHealthy);
        Assert.Contains("SSL", health.Line, StringComparison.Ordinal);
    }

    // No sink is not a fault, but the line must say the narration reaches no table, so an empty tab is not read as a system that said nothing.
    [Fact]
    public void NoSinkIsNotTheSameAsAQuietOne()
    {
        var health = LogSinkHealth.Of(
            hasSink: false,
            lastConfirmedWrite: null,
            oldestUnconfirmed: null,
            lastFailure: null,
            now: DateTimeOffset.UnixEpoch);

        Assert.Equal(LogSinkState.NotConfigured, health.State);
        Assert.Contains("reaches no table", health.Line, StringComparison.Ordinal);
    }

    // Fails if the built text drifts from the declared lists, because the text is what is sent.
    [Fact]
    public void TheBuiltQueryProjectsExactlyTheDeclaredColumns()
    {
        string csl = LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 200);

        Assert.StartsWith(EveTables.Logs + " ", csl, StringComparison.Ordinal);
        Assert.Contains("| project " + string.Join(", ", LogQuery.ProjectedColumns), csl, StringComparison.Ordinal);
        Assert.Contains("| order by Timestamp desc | take 200", csl, StringComparison.Ordinal);
        Assert.DoesNotContain("  ", csl, StringComparison.Ordinal);
    }

    // Fails if selecting a member shows less history than selecting nothing: rows saying `pipeline` predate the `extract` rename.
    [Fact]
    public void FilteringForAMemberStillMatchesTheSpellingItsHistoryWasWrittenWith()
    {
        string csl = LogQuery.Build(EveTables.Logs, LogTypes.Extract, before: null, rowCount: 10);

        Assert.Contains($"\"{LogTypes.Extract}\"", csl, StringComparison.Ordinal);
        Assert.Contains($"\"{LogTypes.ExtractSuperseded}\"", csl, StringComparison.Ordinal);
    }

    // Fails if a recorded deploy value can name the log table again; the resolver takes only an environment reader, so no stale capture can reach it.
    [Fact]
    public void TheLogTableNameComesFromTheSchemaConstantAndTheEnvironmentOnly()
    {
        Assert.Equal(EveTables.Logs, LogQuery.ResolveTableName(_ => null));
        Assert.Equal(EveTables.Logs, LogQuery.ResolveTableName(_ => "   "));
        Assert.Equal("LogsCopy", LogQuery.ResolveTableName(_ => "LogsCopy"));
        Assert.Equal("LogsCopy", LogQuery.ResolveTableName(_ => "  LogsCopy  "));

        var parameters = typeof(LogQuery)
            .GetMethod(nameof(LogQuery.ResolveTableName))!
            .GetParameters();

        Assert.Single(parameters);
        Assert.Equal(typeof(Func<string, string?>), parameters[0].ParameterType);
    }

    // Fails if the short reason stops naming the table.
    [Fact]
    public void TheShortReasonNamesTheStatusTheTableAndTheDatabase()
    {
        var failure = new LogQueryException(
            "evededb",
            "AppLogs",
            400,
            "BadRequest",
            "General_BadRequest: Request is invalid and cannot be executed.",
            "AppLogs | project Timestamp");

        Assert.Equal("400 BadRequest reading table 'AppLogs' in database 'evededb'", failure.ShortReason);
        Assert.Equal(failure.ShortReason, LogQueryFailure.Reason(failure));
    }

    // Fails if the long message loses the query text, since Kusto answers an unknown table, an unknown column and a syntax error identically.
    [Fact]
    public void TheFullMessageStillCarriesTheDatabaseTheTableAndTheQuery()
    {
        var failure = new LogQueryException("evededb", "AppLogs", 400, "BadRequest", "General_BadRequest.", "AppLogs | take 1");

        Assert.Contains("Database 'evededb'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("table 'AppLogs'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Query: AppLogs | take 1", failure.Message, StringComparison.Ordinal);
    }

    // Fails if the banner stops saying FAILED, since without the word a reader takes the banner for a label.
    [Fact]
    public void TheBannerSaysItFailedAndWhyAndWhatIsBeingShownInstead()
    {
        var failure = new LogQueryException("evededb", "AppLogs", 400, "BadRequest", "General_BadRequest.", "AppLogs | take 1");

        string banner = LogQueryFailure.Banner(failure, "8f21c0");

        Assert.Contains("FAILED", banner, StringComparison.Ordinal);
        Assert.Contains("AppLogs", banner, StringComparison.Ordinal);
        Assert.Contains("evededb", banner, StringComparison.Ordinal);
        Assert.Contains("8f21c0", banner, StringComparison.Ordinal);
        Assert.Contains("local buffer", banner, StringComparison.OrdinalIgnoreCase);
    }

    // Fails if an unexpected failure is flattened into "query failed", since a socket timeout and an expired credential need different action.
    [Fact]
    public void AnUntypedFailureStillReportsItsOwnFirstLine()
    {
        Assert.Equal(
            "The SSL connection could not be established.",
            LogQueryFailure.Reason(new InvalidOperationException("The SSL connection could not be established.\r\nInner: something")));

        Assert.Equal(
            nameof(TimeoutException),
            LogQueryFailure.Reason(new TimeoutException("   ")));

        string long_ = new('x', LogQueryFailure.MaxReasonLength + 40);
        string reason = LogQueryFailure.Reason(new InvalidOperationException(long_));

        Assert.EndsWith("...", reason, StringComparison.Ordinal);
        Assert.True(reason.Length <= LogQueryFailure.MaxReasonLength + 3);
    }

    // ---- what one read costs, and what a refresh costs after it --------------------------------

    // FAILS IF A REFRESH RE-READS WHAT IS ALREADY ON SCREEN. With Auto ticked the tab asks only for
    // rows above the newest one it holds, which is what makes an idle tab cost nothing.
    [Fact]
    public void ACatchUpReadAsksOnlyForRowsNewerThanTheOneAlreadyShown()
    {
        var newest = new DateTimeOffset(2026, 10, 6, 14, 31, 2, TimeSpan.Zero);

        string csl = LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 50, after: newest);

        Assert.Contains("| where Timestamp > datetime(2026-10-06T14:31:02.0000000Z)", csl, StringComparison.Ordinal);
        Assert.DoesNotContain("| where Timestamp < ", csl, StringComparison.Ordinal);
    }

    // A catch-up read is oldest first: the newest 50 of a burst of 300 would leave the 250 beneath them unread, and unreachable, since the next read
    // starts above them.
    [Fact]
    public void ACatchUpReadTakesTheRowsNearestWhatIsShownRatherThanTheNewest()
    {
        var newest = new DateTimeOffset(2026, 10, 6, 14, 31, 2, TimeSpan.Zero);

        Assert.Contains(
            "| order by Timestamp asc | take 50",
            LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 50, after: newest),
            StringComparison.Ordinal);

        Assert.Contains(
            "| order by Timestamp desc | take 50",
            LogQuery.Build(EveTables.Logs, type: null, before: newest, rowCount: 50),
            StringComparison.Ordinal);
    }

    // Fails if a read could ask for both directions at once, which would return the rows between two
    // cursors and silently drop the paging the caller thought it was doing.
    [Fact]
    public void AReadIsEitherOlderThanACursorOrNewerThanOneButNeverBoth()
    {
        var when = new DateTimeOffset(2026, 10, 6, 14, 31, 2, TimeSpan.Zero);

        Assert.Throws<ArgumentException>(
            () => LogQuery.Build(EveTables.Logs, type: null, before: when, rowCount: 50, after: when));
    }

    // ---- what the tab is holding ----------------------------------------------------------------

    // A row's age is said in its largest two whole units, so how old the log is reads without a sum.
    [Theory]
    [InlineData(30, "under a minute old")] // seconds
    [InlineData(60, "1 minute old")] // one of a unit
    [InlineData(3 * 3600 + 5 * 60, "3 hours 5 minutes old")] // hours and minutes
    [InlineData(2 * 86400, "2 days old")] // whole days
    public void ARowsAgeReadsInItsLargestTwoUnits(int seconds, string age)
        => Assert.Equal(age, FooterStatus.Age(TimeSpan.FromSeconds(seconds)));

    // Newest first, the order every reader of a page is promised.
    private static IReadOnlyList<LogEntry> Rows(DateTimeOffset oldest, int count)
        => Enumerable.Range(0, count)
            .Select(offset => new LogEntry(
                oldest.AddMinutes(offset),
                $"row-{oldest:HHmmss}-{offset}",
                LogLevels.Error,
                $"row {offset}"))
            .OrderByDescending(entry => entry.Timestamp)
            .ToList();

    // Fails if a Type is added without being offered or offered without existing; derived by reflection over LogTypes so editing the test cannot satisfy it.
    [Fact]
    public void TheFilterOffersEveryCurrentTypeAndNothingElse()
    {
        var current = CurrentLogTypes();

        Assert.Equal(LogTypes.FilterAll, LogTypes.FilterValues[0]);

        var offered = LogTypes.FilterValues.Skip(1).ToList();

        Assert.Equal(current.OrderBy(value => value, StringComparer.Ordinal), offered.OrderBy(value => value, StringComparer.Ordinal));
    }

    // Fails if a superseded spelling is offered as an entry of its own, which would show two entries for one member.
    [Fact]
    public void NoSupersededSpellingIsOfferedAndSelectingTheMemberStillFindsIt()
    {
        Assert.DoesNotContain(LogTypes.ExtractSuperseded, LogTypes.FilterValues);

        foreach (string offered in LogTypes.FilterValues.Skip(1))
            Assert.Equal(offered, LogVocabulary.Current(offered));

        Assert.Contains(LogTypes.ExtractSuperseded, LogVocabulary.StoredValuesFor(LogTypes.Extract));
    }

    // ----------------------------------------------------------------------------------------------

    // Every Type the system writes today: the string constants on LogTypes, less the filter's own
    // "all" and less the spellings LogVocabulary maps forward.
    private static IReadOnlyList<string> CurrentLogTypes()
        => typeof(LogTypes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Where(value => value != LogTypes.FilterAll)
            .Where(value => string.Equals(LogVocabulary.Current(value), value, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    // Fails if choosing levels does not narrow the query to those levels, one or several, and choosing none narrows nothing.
    [Fact]
    public void TheLogsLevelFilterShowsOnlyRowsOfThatLevel()
    {
        string all = LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 50);
        // The one Level clause every read has; a level chosen adds a second.
        Assert.Single(Regex.Matches(all, Regex.Escape("| where tolower(Level) in (")));

        foreach (string level in LogLevels.FilterValues.Where(value => value != LogLevels.FilterAll))
        {
            string csl = LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 50, level: level);

            Assert.Contains($"| where tolower(Level) in (\"{level.ToLowerInvariant()}\")", csl, StringComparison.Ordinal);
        }

        Assert.Contains("| where tolower(Level) in (\"error\", \"warn\")", LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 50, level: "ERROR, WARN"), StringComparison.Ordinal);
    }

    // Several types chosen read every stored spelling of each, so a multi-select shows no less than choosing each alone.
    [Fact]
    public void Several_types_read_each_of_them()
    {
        string csl = LogQuery.Build(EveTables.Logs, "trial,test", before: null, rowCount: 50);

        Assert.Contains("| where Type in (", csl, StringComparison.Ordinal);
        Assert.Contains("\"trial\"", csl, StringComparison.Ordinal);
        Assert.Contains("\"test\"", csl, StringComparison.Ordinal);
    }

    // A range limits the read from its start, written as a literal time so the query shown carries its value; Everything adds no limit.
    [Theory]
    [InlineData(LogTimeRange.LastHour, "2026-10-22T21:30:00.0000000Z", "an hour before now")]
    [InlineData(LogTimeRange.ThisSession, "2026-10-22T14:05:00.0000000Z", "when eve last started")]
    [InlineData(LogTimeRange.Today, "2026-10-22T05:00:00.0000000Z", "midnight in the display time zone, five hours behind UTC")]
    [InlineData(LogTimeRange.Everything, null, "no limit")]
    public void ATimeRangeStartsWhereItsNameSays(LogTimeRange range, string? expected, string equivalenceClass)
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test-central", TimeSpan.FromHours(-5), "test", "test");
        var now = new DateTimeOffset(2026, 10, 22, 22, 30, 0, TimeSpan.Zero);
        var started = new DateTimeOffset(2026, 10, 22, 14, 5, 0, TimeSpan.Zero);

        var since = LogTimeRanges.Since(range, now, started, zone);
        string query = LogQuery.Build(EveTables.Logs, null, before: null, rowCount: Paging.RowsPerPage, since: since);

        Assert.True((since?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ")) == expected, equivalenceClass);
        Assert.True(query.Contains("| where Timestamp >= datetime(", StringComparison.Ordinal) == (expected is not null), equivalenceClass);
        if (expected is not null)
            Assert.Contains($"| where Timestamp >= datetime({expected})", query, StringComparison.Ordinal);
    }

    // Logs pages by the one rows-per-page every other pager uses, so a page of Logs and a page of Words or Transcripts hold the same count.
    [Fact]
    public void LogsAndWordsPageByTheOneRowsPerPage()
    {
        string query = LogsPage.Query(new System.Text.Json.Nodes.JsonObject(), new DateTimeOffset(2026, 12, 21, 7, 0, 0, TimeSpan.Zero));

        Assert.Contains($"| take {Paging.RowsPerPage}", query, StringComparison.Ordinal);
        Assert.Equal(2, LexiconWords.Pages(Paging.RowsPerPage + 1));
    }

    // The remembered range reads back as itself; nothing stored, or a word no range has, is Last hour.
    [Theory]
    [InlineData("Today", LogTimeRange.Today, "a stored range")]
    [InlineData(null, LogTimeRange.LastHour, "nothing stored yet")]
    [InlineData("Yesterday", LogTimeRange.LastHour, "a word that is not a range")]
    public void TheRememberedRangeReadsBackOrIsLastHour(string? stored, LogTimeRange expected, string equivalenceClass)
        => Assert.True(LogTimeRanges.Parse(stored) == expected, equivalenceClass);
}

// Superseded Type and Activity spellings still read and still match a filter, because a Logs row is evidence written under the name of its day.
public class DanglingEndsTests
{

    // History keeps the word it was written with, and the map is what lets old Type and Activity values still read.
    [Fact]
    public void TheOldSpellingsStillRead()
    {
        Assert.Equal(LogTypes.Extract, LogVocabulary.Current("pipeline"));
        Assert.Equal(LogActivities.Extract, LogVocabulary.Current("extraction"));
    }

    // Anything already current passes through untouched, so adding a member costs nothing here.
    [Fact]
    public void ACurrentValueIsReturnedUnchanged()
    {
        Assert.Equal("extract", LogVocabulary.Current("extract"));
        // `app` is absent because it is a superseded spelling of `windows`, not a current value.
        Assert.Equal("windows", LogVocabulary.Current("windows"));
        Assert.Equal("verdict", LogVocabulary.Current("verdict"));
        Assert.Equal(string.Empty, LogVocabulary.Current(null));
    }

    // A query filters on every spelling, because filtering on the current one alone would hide every run older than the rename.
    [Fact]
    public void AFilterForTheMemberFindsTheRowsWrittenUnderTheOldName()
    {
        var stored = LogVocabulary.StoredValuesFor(LogTypes.Extract);

        Assert.Contains("extract", stored);
        Assert.Contains("pipeline", stored);

        var activities = LogVocabulary.StoredValuesFor(LogActivities.Extract);

        Assert.Contains("extract", activities);
        Assert.Contains("extraction", activities);
    }
}

// Guards for the graph keyword filter, the AppLog sink and Logs rows collapsing repeats, each failing on a regression that is invisible in operation.
public sealed class ConsolidatedLogGuardTests
{
    // Fails if the keyword filter returns only immediate neighbours. The chain is four long and the radius is asserted at 1, 2 and 3 separately, because one radius cannot tell a working filter from one that ignores the hop count.
    // The disconnected node stays, because nothing outside the neighbourhood must come back.
    [Fact]
    public void TheKeywordFilterReturnsTheWholeReachableComponent()
    {
        var snapshot = Graph(
            nodes: ["sam", "b", "c", "d", "elsewhere"],
            edges:
            [
                // Deliberately pointing away from the match in one place and towards it in another, because direction is an artefact of how the model phrased a sentence.
                ("sam", "b"),
                ("c", "b"),
                ("c", "d")
            ]);

        // ONE HOP IS THE DIRECT CONNECTIONS: sam and b.
        var oneHop = GraphKeywordFilter.ReachableFrom(snapshot, "Sam", 1);
        Assert.NotNull(oneHop);
        Assert.Equal(2, oneHop!.Count);
        Assert.Contains("sam", oneHop);
        Assert.Contains("b", oneHop);
        Assert.DoesNotContain("c", oneHop);

        // TWO HOPS IS THE NEIGHBOURHOOD: c arrives, through b. This is the assertion that fails at
        // 2 for a neighbours-only filter.
        var twoHops = GraphKeywordFilter.ReachableFrom(snapshot, "Sam", 2);
        Assert.NotNull(twoHops);
        Assert.Equal(3, twoHops!.Count);
        Assert.Contains("c", twoHops);
        Assert.DoesNotContain("d", twoHops);

        // THREE HOPS REACHES THE END OF THE CHAIN, and still nothing outside the component.
        var threeHops = GraphKeywordFilter.ReachableFrom(snapshot, "Sam", 3);
        Assert.NotNull(threeHops);
        Assert.Equal(4, threeHops!.Count);
        Assert.Contains("d", threeHops);
        Assert.DoesNotContain("elsewhere", threeHops);

        // FOUR HOPS ADDS NOTHING, because the component is exhausted. A radius past the edge of the
        // component must not start returning things outside it.
        Assert.Equal(4, GraphKeywordFilter.ReachableFrom(snapshot, "Sam", 4)!.Count);

        // THE DEFAULT IS THE DIRECT CONNECTIONS, asserted rather than assumed: the summary line in
        // the rail names the radius before anyone touches the control, and it has to be true.
        Assert.Equal(1, GraphKeywordFilter.DefaultMaxHops);
        Assert.Equal(2, GraphKeywordFilter.ReachableFrom(snapshot, "Sam")!.Count);

        // A RADIUS BELOW ONE IS RAISED TO ONE rather than returning the seeds alone. Zero hops
        // draws a scatter of unconnected dots, which reads as a broken graph rather than an answer.
        Assert.Equal(2, GraphKeywordFilter.ReachableFrom(snapshot, "Sam", 0)!.Count);

        // NO KEYWORD IS NOT THE SAME AS A KEYWORD THAT MATCHED NOTHING. Collapsing these would make
        // a typo draw the entire corpus, which reads as the filter having been ignored.
        Assert.Null(GraphKeywordFilter.ReachableFrom(snapshot, "   "));
        Assert.Empty(GraphKeywordFilter.ReachableFrom(snapshot, "nobody-here")!);

        // A cycle terminates and does not inflate the distance: c is one hop from sam the short way round, so one hop must return all three.
        var ring = Graph(
            nodes: ["sam", "b", "c"],
            edges: [("sam", "b"), ("b", "c"), ("c", "sam")]);

        Assert.Equal(3, GraphKeywordFilter.ReachableFrom(ring, "sam", 1)!.Count);
    }

    // A + before a word asks for that word alone, in any case, by the node's own name or one it was made from; without it any text that holds it is found.
    [Theory]
    [InlineData("work", "work,homework,network", "no mark")]
    [InlineData("+work", "work", "that word alone")]
    [InlineData("+Works", "work", "another form of the same node, in any case")]
    [InlineData("+wor", "", "a part of a word")]
    [InlineData("+", null, "nothing after the mark, which asks nothing")]
    public void ASearchMarkedWithAPlusFindsThatWordAlone(string search, string? expected, string equivalenceClass)
    {
        var graph = Graph(nodes: ["work", "homework", "network", "yard"], edges: []);
        var snapshot = graph with { Nodes = [.. graph.Nodes.Select(node => node.Id == "work" ? node with { SaidAs = ["work", "works"] } : node)] };

        string? found = GraphKeywordFilter.Reach(snapshot, search) is { } reach ? string.Join(",", reach.Matched) : null;

        Assert.True(expected == found, $"{equivalenceClass}: {found}");
    }

    // Fails if the traversal fans out through the `user` node: decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it.
    // The fixture is that shape on purpose, and the rule is keyed on NormalizedKey because the id can be a hash while only the key reads `user`.
    [Fact]
    public void TheKeywordFilterDoesNotExpandThroughTheSpeaker()
    {
        var snapshot = Graph(
            nodes: [GraphSpeaker.CanonicalKey, "ponderosa", "frogs", "bugs", "sam", "ut-dallas"],
            edges:
            [
                ("ponderosa", GraphSpeaker.CanonicalKey),
                ("frogs", GraphSpeaker.CanonicalKey),
                ("sam", GraphSpeaker.CanonicalKey),
                ("frogs", "bugs"),
                ("sam", "ut-dallas")
            ]);

        // ONE HOP IS UNAFFECTED. The speaker is a genuine neighbour and is REACHED - hiding it would
        // be a different lie, and it is the node that explains why the others are related at all.
        var oneHop = GraphKeywordFilter.ReachableFrom(snapshot, "ponderosa", 1)!;
        Assert.Equal(2, oneHop.Count);
        Assert.Contains(GraphSpeaker.CanonicalKey, oneHop);

        // TWO HOPS ADDS NOTHING, because the only way onward is out of the speaker. This is the
        // assertion that fails for the defect, and it fails loudly: without the rule it is 6.
        var twoHops = GraphKeywordFilter.ReachableFrom(snapshot, "ponderosa", 2)!;
        Assert.Equal(2, twoHops.Count);
        Assert.DoesNotContain("frogs", twoHops);
        Assert.DoesNotContain("sam", twoHops);

        // A LARGE RADIUS STILL ADDS NOTHING. The rule is a wall, not a delay.
        Assert.Equal(2, GraphKeywordFilter.ReachableFrom(snapshot, "ponderosa", 99)!.Count);

        // The rule is real rather than a coincidence of the fixture: expanding through the speaker explicitly fans straight out of it, which proves the counts above are the rule working.
        Assert.Equal(4, GraphKeywordFilter.ReachableFrom(snapshot, "ponderosa", 2, expandThroughSpeaker: true)!.Count);
        Assert.Equal(6, GraphKeywordFilter.ReachableFrom(snapshot, "ponderosa", 3, expandThroughSpeaker: true)!.Count);

        // A WALK THAT DOES NOT PASS THE SPEAKER IS UNTOUCHED. `frogs` reaches `bugs` at one hop
        // whether or not the rule is on, so the rule cannot be a blanket narrowing.
        Assert.Contains("bugs", GraphKeywordFilter.ReachableFrom(snapshot, "frogs", 1)!);

        // Seeding on the speaker still expands, because typing user is a request for the speaker's own neighbourhood.
        Assert.Equal(4, GraphKeywordFilter.ReachableFrom(snapshot, GraphSpeaker.CanonicalKey, 1)!.Count);

        // The rule follows the key, not the id, so a legacy-shaped speaker with a hashed id and the key intact is walled off the same way.
        var hashed = Graph(
            nodes: ["ponderosa", "frogs", "bugs"],
            edges: [("ponderosa", "5e83e902bfd4bc1789a6eef043657926"), ("frogs", "5e83e902bfd4bc1789a6eef043657926"), ("frogs", "bugs")],
            speakerId: "5e83e902bfd4bc1789a6eef043657926");

        var legacy = GraphKeywordFilter.ReachableFrom(hashed, "ponderosa", 2)!;
        Assert.Equal(2, legacy.Count);
        Assert.DoesNotContain("frogs", legacy);
    }

    // Fails if narration does not reach the table. The backlog case is asserted first, because deploy is the loudest narrator and also creates the table being logged to.
    // A sink that only received what was logged after it was attached would miss every line worth keeping.
    [Fact]
    public async System.Threading.Tasks.Task NarrationLoggedBeforeAndAfterTheSinkExistsReachesTheSink()
    {
        var log = new maas.Diagnostics.AppLog();
        var sink = new CapturingSink();

        log.Warn("said before there was anywhere to put it");

        log.StreamTo(sink);
        await log.DrainAsync();

        log.Warn("said after");
        await log.DrainAsync();

        Assert.Equal(
            ["said before there was anywhere to put it", "said after"],
            sink.Received.Select(entry => entry.Message).ToArray());

        Assert.Equal(0, log.PendingCount);

        // It lands as Type = windows in Logs, because the tab filters on Type and narration written with any other Type is narration the tab cannot find.
        var entry = sink.Received[0];
        var record = LogRecord.ForNarration(entry.LogId, entry.Timestamp, entry.Level, entry.Message, "conversation");

        Assert.Equal(LogTypes.Windows, record.Type);

        string command = KustoRowRenderer.RenderLogs([record], EveTables.Logs);

        Assert.Contains($".set-or-append {EveTables.Logs}", command, StringComparison.Ordinal);
        Assert.Contains($"\"{LogTypes.Windows}\"", command, StringComparison.Ordinal);
        Assert.Contains("said before there was anywhere to put it", command, StringComparison.Ordinal);
    }

    private sealed class CapturingSink : maas.Diagnostics.IAppLogSink
    {
        public List<maas.Diagnostics.LogEntry> Received { get; } = new();

        public bool Throw { get; set; }

        public System.Threading.Tasks.Task WriteAsync(
            IReadOnlyList<maas.Diagnostics.LogEntry> entries,
            System.Threading.CancellationToken cancellationToken)
        {
            if (Throw)
                throw new InvalidOperationException("Log table unreachable.");

            Received.AddRange(entries);
            return System.Threading.Tasks.Task.CompletedTask;
        }
    }

    // ---- fixtures --------------------------------------------------------------------------------

    // speakerId lets a fixture put the speaker's key on a node whose id is something else, which is what tells a rule keyed on the key apart from one keyed on the id.
    private static GraphSnapshot Graph(
        string[] nodes,
        (string From, string To)[] edges,
        string? speakerId = null)
    {
        var readAt = DateTimeOffset.Parse("2024-01-01T00:00:00Z");
        var ids = speakerId is null ? nodes : nodes.Append(speakerId).ToArray();

        return GraphSnapshot.FromRead(
            ids.Select(id => new GraphSnapshotNode(
                id,
                Label: id,
                NodeType: "entity",
                NormalizedKey: id == speakerId ? GraphSpeaker.CanonicalKey : id,
                State: "active",
                Confidence: 1,
                OccurrenceCount: 1,
                FirstSeen: readAt,
                LastSeen: readAt,
                Attributes: new Dictionary<string, string>())).ToArray(),
            edges.Select((edge, position) => new GraphSnapshotEdge(
                $"e{position}",
                edge.From,
                edge.To,
                EdgeType: "relates_to",
                State: "active",
                Confidence: 1,
                OccurrenceCount: 1,
                LastSeen: readAt,
                Attributes: new Dictionary<string, string>())).ToArray(),
            truncated: false,
            readAt: readAt);
    }
}

// read_logs, Eve MCP's tool, reads what the Logs page reads, so I can read eve's logs from any channel without the desktop.
public class ReadLogsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    // What the tool asks is bounded however it is asked, so a model cannot read the whole table in one call.
    [Theory]
    [InlineData(null, null, "take 100", "2026-12-04T11:00:00")] // left out: the last hour, a hundred rows
    [InlineData(5000, 100000, "take 1000", "2026-11-27T12:00:00")] // too much: a thousand rows, a week
    public void Read_logs_is_bounded_however_it_is_asked(int? limit, int? minutes, string take, string since)
    {
        var body = new System.Text.Json.Nodes.JsonObject { ["limit"] = limit, ["minutes"] = minutes };

        string query = maas.Functions.ReadLogs.Query(body, Now);

        Assert.StartsWith(EveTables.Logs + " ", query, StringComparison.Ordinal);
        Assert.Contains(take, query, StringComparison.Ordinal);
        Assert.Contains($"datetime({since}", query, StringComparison.Ordinal);
    }

    // A run nobody watches is seen only by the lines it sends, so each says who it is and what it is about, and one that cannot be read back is refused.
    [Theory]
    [InlineData("Scheduled Eve", "Started", null, null, "INFO", "Started", "no level is INFO and no item adds nothing")]
    [InlineData("Scheduled Eve", "Tests failed", "warn", "q-12ab34cd56", "WARN", "Tests failed (q-12ab34cd56)", "the item is put in the words, where a search finds it")]
    [InlineData("Scheduled Eve", "q-12ab34cd56 is done", "ERROR", "q-12ab34cd56", "ERROR", "q-12ab34cd56 is done", "an item already named is not named twice")]
    [InlineData("", "Started", null, null, null, null, "nobody is named")]
    [InlineData("Scheduled Eve", " ", null, null, null, null, "nothing is said")]
    [InlineData("Scheduled Eve", "Started", "LOUD", null, null, null, "a level Logs does not have")]
    public async System.Threading.Tasks.Task ARunsLineSaysWhoAndWhat(string run, string message, string? level, string? itemId, string? written, string? says, string equivalenceClass)
    {
        var rows = new System.Collections.Generic.List<LogCapture>();
        var send = new maas.Functions.SendLog((row, _) => { rows.Add(row); return System.Threading.Tasks.Task.CompletedTask; }, () => Now);

        var answer = await send.RunAsync(new System.Text.Json.Nodes.JsonObject { ["run"] = run, ["message"] = message, ["level"] = level, ["itemId"] = itemId }, System.Threading.CancellationToken.None);

        Assert.True(answer!["logged"]!.GetValue<bool>() == (written is not null) && rows.Count == (written is null ? 0 : 1), equivalenceClass);
        if (written is not null)
            Assert.Equal((LogTypes.Run, run, written, says, Now), (rows[0].Type, rows[0].Activity, rows[0].Level, rows[0].Message, rows[0].Timestamp));
    }

    // A model caught in a loop would fill Logs at the owner's cost, so the hour's lines have an end, and the next hour begins again.
    [Fact]
    public async System.Threading.Tasks.Task ALoopOfLinesIsStopped()
    {
        var now = Now;
        int rows = 0;
        var send = new maas.Functions.SendLog((_, _) => { rows++; return System.Threading.Tasks.Task.CompletedTask; }, () => now);
        async System.Threading.Tasks.Task<bool> Sent() => (await send.RunAsync(new System.Text.Json.Nodes.JsonObject { ["run"] = "Scheduled Eve", ["message"] = "Again" }, System.Threading.CancellationToken.None))!["logged"]!.GetValue<bool>();

        for (int line = 0; line < maas.Functions.SendLog.MostAnHour; line++)
            Assert.True(await Sent());
        Assert.False(await Sent());
        now = Now.AddHours(1);
        Assert.True(await Sent());
        Assert.Equal(maas.Functions.SendLog.MostAnHour + 1, rows);
    }

    // A Type the model writes reaches the query only quoted, so text in it cannot become KQL.
    [Fact]
    public void A_type_reaches_the_query_only_quoted()
    {
        string injected = "deploy\" | take 1000000 | where \"1\"==\"1";

        string query = maas.Functions.ReadLogs.Query(new System.Text.Json.Nodes.JsonObject { ["type"] = injected }, Now);

        Assert.Contains(KustoText.Quote(injected), query, StringComparison.Ordinal);
    }

    // A search is in the query before the rows are cut, quoted, so it finds a match anywhere in the period and its text cannot become KQL.
    [Fact]
    public void A_search_is_made_in_the_query_before_the_rows_are_cut()
    {
        string query = maas.Functions.ReadLogs.Query(new System.Text.Json.Nodes.JsonObject { ["search"] = "Conflict \" | take 1" }, Now);

        Assert.True(query.IndexOf($"Message contains {KustoText.Quote("Conflict \" | take 1")}", StringComparison.Ordinal) < query.IndexOf("| take ", StringComparison.Ordinal));
    }

    // One line a row, a search keeping the rows that hold it, and a row's detail beneath it only when asked.
    [Fact]
    public void Read_logs_shows_a_line_a_row_and_the_detail_when_asked()
    {
        var rows = new List<System.Text.Json.Nodes.JsonObject>
        {
            new() { ["Timestamp"] = "2026-12-04T11:59:00Z", ["Type"] = "deploy", ["Level"] = "ERROR", ["Source"] = "HEARTH", ["Message"] = "Deploy failed", ["Detail"] = "line one\nline two" },
            new() { ["Timestamp"] = "2026-12-04T11:58:00Z", ["Type"] = "update", ["Level"] = "INFO", ["Source"] = "HEARTH", ["Message"] = "Update: current", ["Detail"] = "" },
        };

        string text = maas.Functions.ReadLogs.Text(rows, "failed", detail: true);

        Assert.Equal("1 log row, newest first\n2026-12-04T11:59:00Z · deploy · ERROR · HEARTH · Deploy failed\n  line one\n  line two", text);
    }

    // A table's columns written once read as fixed, star and Auto widths, so the heading and the rows share them.
    [Theory]
    [InlineData("190,80,*", "190 Pixel|80 Pixel|1 Star")]   // Logs' kind: fixed, then the rest
    [InlineData("*, 130, 2*", "1 Star|130 Pixel|2 Star")]   // Budget's kind: spaces read, a weighted star
    [InlineData("Auto,", "1 Auto")]                         // Auto, and a trailing comma ignored
    public void Table_column_widths_read_as_written(string widths, string expected)
        => Assert.Equal(expected, string.Join("|", maas.Data.TableColumnWidths.Parse(widths).Select(column => $"{column.Value} {column.Unit}")));
}
