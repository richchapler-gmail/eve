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
// A failed read must not look like an empty one: eve-documentation/DECISIONS.md#decision-a-failed-read-is-not-an-empty-result.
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

    // WHY SILENCE IS NOT THE MEASURE. Logs takes failures and the narrated types and nothing else, so
    // a healthy system writes nothing for hours: eve-documentation/DECISIONS.md#decision-what-a-log-row-must-and-must-not-say.
    // What is wrong is a row handed to the sink that never came back confirmed, and that is what is
    // alarmed on.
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
        var stopped = new System.Net.Http.HttpRequestException("No such host is known. (evedataexplorer.westus3.kusto.windows.net:443)");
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

    // The one bar: shown while anything runs, moving until something says how far along it is, then filled to that, and gone when the last ends.
    // Its line is the activity alone, with no page name in front:. The page's line is not said twice while the status line carries the same
    // words.
    [Theory]
    [InlineData("All tests pass: 2,705 of 2,705.", "All tests pass: 2,705 of 2,705.", "")] // the verdict while it is news
    [InlineData("All tests pass: 2,705 of 2,705.", "", "All tests pass: 2,705 of 2,705.")] // the verdict once the news fades
    [InlineData("1–50 of 2,705", "Building eve-tests: elapsed 1:17s", "1–50 of 2,705")] // a page line beside other news
    public void ThePagesLineIsNotSaidTwice(string pageLine, string statusLine, string shown)
        => Assert.Equal(shown, FooterStatus.PageLineShown(pageLine, statusLine));

    // The footer is one left-aligned line, the run's news first and the page's own line after it.
    [Theory]
    [InlineData("Building eve-tests: elapsed 1:17s", "1–50 of 2,705", "Building eve-tests: elapsed 1:17s | 1–50 of 2,705")] // both, the run's first
    [InlineData("", "1–50 of 2,705", "1–50 of 2,705")] // nothing running, the page's line alone
    [InlineData("Reading older Logs", "", "Reading older Logs")] // a page with nothing to count
    [InlineData("All tests pass: 2,705 of 2,705.", "All tests pass: 2,705 of 2,705.", "All tests pass: 2,705 of 2,705.")] // the same words said once
    public void TheFooterSaysTheRunThenThePageOnOneLine(string statusLine, string pageLine, string shown)
        => Assert.Equal(shown, FooterStatus.Combined(statusLine, pageLine));

    // A table's footer sets its facts apart as the status line does, an absent fact left out rather than shown as an empty part.
    [Fact]
    public void ATableFootersFactsAreSetApartAndAnAbsentOneIsLeftOut()
        => Assert.Equal("2,765 texts | Last updated 10:58:26", FooterStatus.Join("2,765 texts", null, "  ", " Last updated 10:58:26 "));

    // Last hour on December 1 at 18:22 showed rows from 15:24 and missed 15:55's, because a refresh only added newer rows; a sliding range is read whole.
    [Theory]
    [InlineData(LogTimeRange.LastHour, true)] // its start moves every minute
    [InlineData(LogTimeRange.Today, true)] // its start moves at midnight
    [InlineData(LogTimeRange.ThisSession, false)] // fixed at when eve started
    [InlineData(LogTimeRange.Everything, false)] // no start at all
    public void ARangeWhoseStartMovesIsReadWholeOnRefresh(LogTimeRange range, bool slides)
        => Assert.Equal(slides, LogTimeRanges.Slides(range));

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
            "evedatabase",
            "AppLogs",
            400,
            "BadRequest",
            "General_BadRequest: Request is invalid and cannot be executed.",
            "AppLogs | project Timestamp");

        Assert.Equal("400 BadRequest reading table 'AppLogs' in database 'evedatabase'", failure.ShortReason);
        Assert.Equal(failure.ShortReason, LogQueryFailure.Reason(failure));
    }

    // Fails if the long message loses the query text, since Kusto answers an unknown table, an unknown column and a syntax error identically.
    [Fact]
    public void TheFullMessageStillCarriesTheDatabaseTheTableAndTheQuery()
    {
        var failure = new LogQueryException("evedatabase", "AppLogs", 400, "BadRequest", "General_BadRequest.", "AppLogs | take 1");

        Assert.Contains("Database 'evedatabase'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("table 'AppLogs'", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Query: AppLogs | take 1", failure.Message, StringComparison.Ordinal);
    }

    // Fails if the banner stops saying FAILED, since without the word a reader takes the banner for a label.
    [Fact]
    public void TheBannerSaysItFailedAndWhyAndWhatIsBeingShownInstead()
    {
        var failure = new LogQueryException("evedatabase", "AppLogs", 400, "BadRequest", "General_BadRequest.", "AppLogs | take 1");

        string banner = LogQueryFailure.Banner(failure, "8f21c0");

        Assert.Contains("FAILED", banner, StringComparison.Ordinal);
        Assert.Contains("AppLogs", banner, StringComparison.Ordinal);
        Assert.Contains("evedatabase", banner, StringComparison.Ordinal);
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

    // FAILS IF A CATCH-UP READ IS ORDERED NEWEST FIRST. Taking the newest 50 of a burst of 300 would
    // leave the 250 between them and the page below unread, and unreachable: the next read starts
    // above them. Ascending takes the rows that sit directly on top of what is shown.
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

    // Fails if the footer stops saying how old the newest row is, because that is the question a reader asks of a tab that looks stale.
    [Fact]
    public void TheFooterSaysHowOldTheNewestRowIs()
    {
        var page = new LogPage();

        Assert.Equal("No rows", page.Describe(DateTimeOffset.UnixEpoch));

        var oldest = new DateTimeOffset(2026, 10, 6, 14, 31, 2, TimeSpan.Zero);
        var newest = oldest.AddMinutes(49);

        page.Replace(Rows(oldest, count: 50));

        Assert.Equal("Newest 4 minutes old", page.Describe(newest.AddMinutes(4)));
    }

    // A row's age is said in its largest two whole units, so how old the log is reads without a sum.
    [Theory]
    [InlineData(30, "under a minute old")] // seconds
    [InlineData(60, "1 minute old")] // one of a unit
    [InlineData(3 * 3600 + 5 * 60, "3 hours 5 minutes old")] // hours and minutes
    [InlineData(2 * 86400, "2 days old")] // whole days
    public void ARowsAgeReadsInItsLargestTwoUnits(int seconds, string age)
        => Assert.Equal(age, FooterStatus.Age(TimeSpan.FromSeconds(seconds)));

    // Fails if a catch-up read landed anywhere but the top, which would put new rows under old ones
    // in a list the reader reads downwards through time.
    [Fact]
    public void RowsFromACatchUpReadGoAboveWhatWasAlreadyHeld()
    {
        var page = new LogPage();
        var noon = new DateTimeOffset(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

        page.Replace(Rows(noon, count: 3));

        Assert.Equal(noon.AddMinutes(2), page.Newest);
        Assert.Equal(noon, page.Oldest);

        page.AddNewer(Rows(noon.AddMinutes(10), count: 2));

        Assert.Equal(5, page.Count);
        Assert.Equal(noon.AddMinutes(11), page.Newest);
        Assert.Equal(noon, page.Oldest);
        Assert.Equal(noon.AddMinutes(11), page.Entries[0].Timestamp);
    }

    // Fails if "Load older" stopped deepening: the older page belongs underneath, and the newest row
    // must not move, or the next catch-up read would re-read everything above it.
    [Fact]
    public void LoadOlderAddsUnderneathAndLeavesTheCatchUpCursorAlone()
    {
        var page = new LogPage();
        var noon = new DateTimeOffset(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

        page.Replace(Rows(noon, count: 3));
        page.AddOlder(Rows(noon.AddHours(-1), count: 4));

        Assert.Equal(7, page.Count);
        Assert.Equal(noon.AddMinutes(2), page.Newest);
        Assert.Equal(noon.AddHours(-1), page.Oldest);
    }

    // Fails if a row could be drawn twice. A top-up overlaps what is held by LateArrival, so the overlap
    // must come to nothing rather than to a doubled line.
    [Fact]
    public void ARowThatIsAlreadyHeldIsNotAddedAgain()
    {
        var page = new LogPage();
        var noon = new DateTimeOffset(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

        var rows = Rows(noon, count: 3);

        page.Replace(rows);

        Assert.Equal(0, page.AddNewer(rows));
        Assert.Equal(0, page.AddOlder(rows));
        Assert.Equal(3, page.Count);
    }

    // Fails if a row that landed after the last read but is stamped before its newest row is never shown,
    // which is how Log's newest row came to trail the last row written.
    [Fact]
    public void ARowThatLandsLateIsReadAgainAndDrawnInItsPlace()
    {
        var page = new LogPage();
        var noon = new DateTimeOffset(2026, 10, 6, 12, 0, 0, TimeSpan.Zero);

        page.Replace(Rows(noon, count: 3));
        Assert.Equal(noon.AddMinutes(2) - LogPage.LateArrival, page.TopUpCursor);

        var late = new LogEntry(noon.AddMinutes(1).AddSeconds(30), "late", LogLevels.Error, "late row");
        Assert.Equal(1, page.AddNewer([.. Rows(noon, count: 3), late]));

        Assert.Equal(4, page.Count);
        Assert.Equal("late", page.Entries[1].LogId);
    }

    // Fails if a filter change kept the old page: its cursors point into a set the new filter does
    // not admit, so the next read would start part-way through the new one.
    [Fact]
    public void AFilterChangeThrowsAwayTheCursorsAsWellAsTheRows()
    {
        var page = new LogPage();

        page.Replace(Rows(new DateTimeOffset(2026, 10, 6, 12, 0, 0, TimeSpan.Zero), count: 3));
        page.Reset();

        Assert.True(page.IsEmpty);
        Assert.Null(page.Newest);
        Assert.Null(page.Oldest);
        Assert.Equal("No rows", page.Describe(DateTimeOffset.UnixEpoch));
    }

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

    // Fails if the failed page stops carrying the same banner text the tab paints as failed.
    [Fact]
    public void TheFailedDisplayResultCarriesTheBannerText()
    {
        string reason = "Azure Data Explorer cluster evedataexplorer is stopped, so the read cannot reach it";

        var result = new LogDisplayResult(
            LogQueryFailure.Banner(reason, "8f21c0"),
            [],
            reason);

        Assert.True(result.Failed);
        Assert.Equal("Data Explorer logs FAILED: " + reason + ". Showing the local buffer for session 8f21c0 instead.", result.SourceLabel);
    }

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
        string query = LogQuery.Build(EveTables.Logs, null, before: null, rowCount: LogQuery.PageSize, since: since);

        Assert.True((since?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ")) == expected, equivalenceClass);
        Assert.True(query.Contains("| where Timestamp >= datetime(", StringComparison.Ordinal) == (expected is not null), equivalenceClass);
        if (expected is not null)
            Assert.Contains($"| where Timestamp >= datetime({expected})", query, StringComparison.Ordinal);
    }

    // The remembered range reads back as itself; nothing stored, or a word no range has, is Last hour.
    [Theory]
    [InlineData("Today", LogTimeRange.Today, "a stored range")]
    [InlineData(null, LogTimeRange.LastHour, "nothing stored yet")]
    [InlineData("Yesterday", LogTimeRange.LastHour, "a word that is not a range")]
    public void TheRememberedRangeReadsBackOrIsLastHour(string? stored, LogTimeRange expected, string equivalenceClass)
        => Assert.True(LogTimeRanges.Parse(stored) == expected, equivalenceClass);
}

// Log rows retain their detail when identical messages are grouped, so expanding or copying a group keeps every run's evidence.
public sealed class LogsTabDetailTests
{
    private static LogEntry Entry(
        string message,
        string detail = "",
        int secondsAgo = 0,
        string type = LogTypes.Extract,
        string logId = "")
        => new(
            Timestamp: new DateTimeOffset(2026, 9, 29, 14, 0, 0, TimeSpan.Zero).AddSeconds(-secondsAgo),
            LogId: string.IsNullOrEmpty(logId) ? Guid.NewGuid().ToString("n") : logId,
            Level: LogLevels.Info,
            Message: message,
            Type: type,
            Activity: LogActivities.Extract,
            Outcome: string.Empty,
            Channel: CostChannels.System,
            TurnId: "",
            Detail: detail);

    // The collapsing of repeats the tab and Copy both draw from, with no selector.
    // Log's search finds a row by any text it holds, in any case, and an empty search keeps every row.
    [Theory]
    [InlineData(TextOperator.Contains, "", true)]                    // no search: every row
    [InlineData(TextOperator.Contains, "enrich failed", true)]       // the message, in another case
    [InlineData(TextOperator.Contains, "turn-42", true)]             // the TurnId
    [InlineData(TextOperator.Contains, "timeout", true)]             // the detail
    [InlineData(TextOperator.Contains, "gamepad", false)]            // text the row does not hold
    [InlineData(TextOperator.DoesNotContain, "timeout", false)]      // does not contain hides a row any of whose texts holds it
    [InlineData(TextOperator.DoesNotContain, "gamepad", true)]       // and keeps a row none of whose texts does
    [InlineData(TextOperator.IsEqualTo, "enrich failed", true)]      // is equal to, one whole text in another case
    [InlineData(TextOperator.IsEqualTo, "enrich", false)]            // is equal to, part of a text is not enough
    [InlineData(TextOperator.StartsWith, "enrich", true)]            // starts with, the front of a text
    [InlineData(TextOperator.StartsWith, "failed", false)]           // starts with, the middle of a text is not enough
    public void LogSearchFindsARowByAnyTextItHolds(TextOperator op, string search, bool found)
        => Assert.Equal(found, LogRowView.Matches(
            new LogEntry(DateTimeOffset.UnixEpoch, "id", "Error", "Enrich Failed", TurnId: "turn-42", Detail: "{\"error\":\"Timeout\"}"), new TextFilter(op, search)));

    private static LogRow[] CollapseRepeats(params LogEntry[] entries) => [.. LogRowView.CollapseRepeats(entries, null, null)];

    // Fails if a collapsed line cannot be opened, since a count with no way to see what it counted asks to be trusted.
    [Fact]
    public void ACollapsedLineOpensIntoItsRowsNewestFirstAndClosesAgain()
    {
        var rows = CollapseRepeats(
            Entry("Written", detail: "{\"Model\":\"claude-sonnet-5\"}", secondsAgo: 0, logId: "newest"),
            Entry("Written", detail: "{\"Model\":\"claude-sonnet-5\"}", secondsAgo: 10, logId: "middle"),
            Entry("Written", detail: "{\"Model\":\"claude-sonnet-5\"}", secondsAgo: 20, logId: "oldest"));

        var collapsed = Assert.Single(rows);
        Assert.Equal(3, collapsed.RepeatCount);
        Assert.True(collapsed.CanExpand);
        Assert.Contains("[x3]", collapsed.DisplayMessage, StringComparison.Ordinal);

        // Closed: one line.
        Assert.Single(LogRowView.Flatten(rows));

        collapsed.ToggleOpen();
        Assert.True(collapsed.IsExpanded);

        var opened = LogRowView.Flatten(rows);

        // The header, then every row it counts including the newest, so a group saying [x3] opens to show three.
        Assert.Equal(4, opened.Count);
        Assert.Same(collapsed, opened[0]);
        Assert.Equal(["newest", "newest", "middle", "oldest"], opened.Select(row => row.LogId));

        // Newest first, which is the order the tab reads in everywhere else.
        Assert.True(opened[2].Timestamp > opened[3].Timestamp);

        // Each opened row stands only for itself, so none of them carries a count.
        Assert.All(opened.Skip(1), row => Assert.Equal(1, row.RepeatCount));

        // And every one of them is flagged as a member, which is what the tab draws the rounded box from.
        Assert.All(opened.Skip(1), row => Assert.True(row.IsGroupMember));
        Assert.False(opened[0].IsGroupMember);

        collapsed.ToggleOpen();
        Assert.False(collapsed.IsExpanded);
        Assert.Single(LogRowView.Flatten(rows));
    }

    // Fails if Detail opens as raw JSON on one line rather than as readable key and value lines.
    [Fact]
    public void ASingleRowOpensItsDetailAsKeyAndValueLinesAndClosesAgain()
    {
        var row = LogRow.From(Entry(
            "Extract: Written",
            detail: "{\"TurnId\":\"turn-1\",\"Model\":\"claude-sonnet-5\"}"));

        Assert.False(row.CanExpand);
        Assert.True(row.HasDetail);
        Assert.False(row.ShowsDetail);

        row.ToggleOpen();
        Assert.True(row.ShowsDetail);

        string[] lines = row.DetailText.Split('\n');

        // One key per line, because a single line of JSON hides the model among the other fields.
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.Contains(": ", line, StringComparison.Ordinal));

        // The model leads, because it is the field the tab could not answer for.
        Assert.StartsWith("  Model: claude-sonnet-5", lines[0], StringComparison.Ordinal);
        Assert.Contains("TurnId: turn-1", row.DetailText, StringComparison.Ordinal);

        // No JSON punctuation survives into the rendering of a well-formed object.
        Assert.DoesNotContain("{", row.DetailText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"", row.DetailText, StringComparison.Ordinal);

        row.ToggleOpen();
        Assert.False(row.ShowsDetail);

        // A row that carried no Detail has no Detail to open, but still opens its message from one line to the whole of it.
        var bare = LogRow.From(Entry("a narration line", detail: ""));
        Assert.False(bare.HasDetail);
        Assert.True(bare.ShowsMessageLine);
        bare.ToggleOpen();
        Assert.False(bare.ShowsDetail);
        Assert.True(bare.ShowsWholeMessage);
        Assert.False(bare.ShowsMessageLine);

        // Detail that will not parse is shown verbatim rather than hidden behind a message about it.
        var broken = LogRow.From(Entry("odd row", detail: "not json at all"));
        Assert.True(broken.HasDetail);
        Assert.Contains("not json at all", broken.DetailText, StringComparison.Ordinal);
    }

    // Fails if Copy writes anything but every row it read, uncollapsed, each followed by its full Detail.
    [Fact]
    public void CopyWritesEveryRowItReadUncollapsedWithItsDetail()
    {
        var rows = CollapseRepeats(
            Entry("Scored", detail: "{\"Model\":\"claude-sonnet-5\",\"TurnId\":\"turn-1\"}", secondsAgo: 0),
            Entry("Scored", detail: "{\"Model\":\"claude-sonnet-5\",\"TurnId\":\"turn-2\"}", secondsAgo: 10),
            Entry("a narration line", detail: "", secondsAgo: 20, type: LogTypes.Windows));

        // Nothing is open on screen. Copy does not care: what is copied is what was read.
        Assert.Equal(2, rows.Length);
        Assert.Equal(2, LogRowView.Flatten(rows).Count);

        string text = LogRowView.ToClipboard(rows);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        // Three rows, two of which carry Detail: three row lines plus four Detail lines.
        Assert.Equal(3, LogRowView.UncollapsedCount(rows));
        Assert.Equal(7, lines.Length);

        // Uncollapsed: the count marker that stands in for the hidden rows is not written, because
        // the rows themselves are.
        Assert.DoesNotContain("[x2]", text, StringComparison.Ordinal);

        // Both rows' Detail is present, including the turn that differs between them.
        Assert.Contains("TurnId: turn-1", text, StringComparison.Ordinal);
        Assert.Contains("TurnId: turn-2", text, StringComparison.Ordinal);

        // A row's Detail follows that row rather than being gathered at the end.
        int firstRow = text.IndexOf("TurnId: turn-1", StringComparison.Ordinal);
        int secondRow = text.IndexOf("a narration line", StringComparison.Ordinal);
        Assert.True(firstRow < secondRow);
    }

    // Fails if Copy writes the rows already on screen: a run logged after the tab opened must be in the paste, first,
    // because the paste is read from the table when Copy is pressed. The 2026-10-21 copies stopped inside the run before.
    [Fact]
    public async System.Threading.Tasks.Task ARunLoggedAfterTheTabOpenedIsInTheCopy()
    {
        LogEntry earlier = Entry("Deploy All finished: 70 confirmed", secondsAgo: 60, type: LogTypes.Deploy);
        LogEntry later = Entry("Deploy All finished: 70 confirmed, 0 failed", secondsAgo: 0, type: LogTypes.Deploy);

        // What the tab drew when it opened holds the earlier run only.
        var page = new LogPage();
        page.Replace([earlier]);
        var drawn = LogRowView.CollapseRepeats(page.Entries, null, null);
        Assert.DoesNotContain(later.Message, LogRowView.ToClipboard(drawn), StringComparison.Ordinal);

        // The table, read when Copy is pressed, has both.
        IReadOnlyList<LogEntry> table = [earlier, later];
        var (text, count) = await LogRowView.CopyAsync(() => System.Threading.Tasks.Task.FromResult(table), null, null);

        Assert.Equal(2, count);
        Assert.Contains(later.Message, text, StringComparison.Ordinal);
        Assert.Contains(earlier.Message, text, StringComparison.Ordinal);
    }

    // Fails if Copy stops at the rows one read returns: a Deploy All longer than a page was cut off mid-run on 2026-11-29,
    // because Copy was handed the page drawn. Every page is read, each older than the oldest row of the last.
    [Fact]
    public async System.Threading.Tasks.Task CopyReadsEveryPageUntilOneComesBackShort()
    {
        var table = Enumerable.Range(0, 7).Select(i => Entry($"row {i}", secondsAgo: i)).ToList();
        var cursors = new List<DateTimeOffset?>();

        var rows = await LogRowView.ReadAllAsync(before =>
        {
            cursors.Add(before);
            IReadOnlyList<LogEntry> page = table.Where(entry => before is null || entry.Timestamp < before).Take(3).ToList();
            return System.Threading.Tasks.Task.FromResult(page);
        }, pageSize: 3);

        Assert.Equal(7, rows.Count);
        Assert.Equal(3, cursors.Count);
        Assert.Null(cursors[0]);
        Assert.Equal(table[2].Timestamp, cursors[1]);
    }

    // A range of Everything on a busy table stops at the ceiling rather than holding the app on one read.
    [Fact]
    public async System.Threading.Tasks.Task CopyStopsAtItsCeiling()
    {
        int reads = 0;
        var rows = await LogRowView.ReadAllAsync(before =>
        {
            reads++;
            IReadOnlyList<LogEntry> page = Enumerable.Range(0, 4).Select(i => Entry($"read {reads} row {i}", secondsAgo: reads * 10 + i)).ToList();
            return System.Threading.Tasks.Task.FromResult(page);
        }, pageSize: 4, limit: 10);

        Assert.Equal(10, rows.Count);
        Assert.Equal(3, reads);
    }

    // Copy writes oldest first, so a pasted block reads top to bottom, whatever order the read handed the rows in.
    [Fact]
    public async System.Threading.Tasks.Task CopyWritesTheLinesOldestFirst()
    {
        LogEntry first = Entry("Deploy All started", secondsAgo: 120, type: LogTypes.Deploy);
        LogEntry middle = Entry("Key Vault confirmed", secondsAgo: 60, type: LogTypes.Deploy);
        LogEntry last = Entry("Deploy All finished", secondsAgo: 0, type: LogTypes.Deploy);
        IReadOnlyList<LogEntry> read = [last, first, middle];

        var (text, count) = await LogRowView.CopyAsync(() => System.Threading.Tasks.Task.FromResult(read), null, null);

        Assert.Equal(3, count);
        Assert.StartsWith(LogRow.From(first).ToClipboardBlock(), text, StringComparison.Ordinal);
        Assert.True(text.IndexOf(first.Message, StringComparison.Ordinal) < text.IndexOf(middle.Message, StringComparison.Ordinal));
        Assert.True(text.IndexOf(middle.Message, StringComparison.Ordinal) < text.IndexOf(last.Message, StringComparison.Ordinal));
    }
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

    // Fails if the traversal fans out through the `user` node: eve-documentation/DECISIONS.md#decision-graph-traversal-reaches-the-speaker-but-never-expands-through-it.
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

    // Fails if a failed write silently drops the rows: rows leave the queue only once a write has been accepted.
    // The failure must not be logged through the thing that failed, or it would queue a row that fails and queues another, so the entry count is asserted unchanged.
    [Fact]
    public async System.Threading.Tasks.Task AFailedWriteKeepsTheRowsAndDoesNotNarrateItsOwnFailure()
    {
        var log = new maas.Diagnostics.AppLog();
        var sink = new CapturingSink { Throw = true };

        log.StreamTo(sink);
        log.Warn("this must survive the outage");
        await log.DrainAsync();

        Assert.Equal(1, log.PendingCount);
        Assert.Single(log.GetEntries());

        // The outage clears and the backlog goes out on the next drain, without a retry loop.
        sink.Throw = false;
        await log.DrainAsync();

        Assert.Equal(0, log.PendingCount);
        Assert.Equal(["this must survive the outage"], sink.Received.Select(e => e.Message).ToArray());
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

    // Fails if collapsing hides a difference instead of a repetition: Level is part of identity, a real extraction splits two stretches of idle, and detail rows that read alike are separate things the run did.
    [Fact]
    public void CollapsingGroupsRepetitionAndNothingElse()
    {
        var now = DateTimeOffset.Parse("2026-09-21T20:00:00Z", CultureInfo.InvariantCulture);

        // Newest first, the order the tab renders in.
        var rows = new[]
        {
            Entry(now,                    "INFO",  "nothing owed, nothing run", LogTypes.Extract),
            Entry(now.AddMinutes(-1),     "INFO",  "nothing owed, nothing run", LogTypes.Extract),
            Entry(now.AddMinutes(-2),     "INFO",  "nothing owed, nothing run", LogTypes.Extract),
            Entry(now.AddMinutes(-3),     "INFO",  "extracted 1 transcript",    LogTypes.Extract),
            Entry(now.AddMinutes(-4),     "INFO",  "nothing owed, nothing run", LogTypes.Extract),
            Entry(now.AddMinutes(-5),     "ERROR", "nothing owed, nothing run", LogTypes.Extract)
        };

        var collapsed = CollapseRepeats(rows);

        // Three idle at the top collapse to one carrying a count of three..
        Assert.Equal(4, collapsed.Count);
        Assert.Equal(3, collapsed[0].RepeatCount);

        // ...spanning the window they really covered, oldest to newest.
        Assert.Equal(now.AddMinutes(-2), collapsed[0].OldestTimestamp);
        Assert.Equal(now, collapsed[0].Timestamp);

        // The extraction splits them rather than being swallowed.
        Assert.Equal(1, collapsed[1].RepeatCount);
        Assert.Contains("extracted 1 transcript", collapsed[1].Message, StringComparison.Ordinal);

        // The idle pass below it does NOT join the three above, because they are not adjacent.
        Assert.Equal(1, collapsed[2].RepeatCount);

        // And the failing pass stays its own line despite reading identically.
        Assert.Equal(1, collapsed[3].RepeatCount);
        Assert.Equal("ERROR", collapsed[3].Level);
    }

    // A run's detail rows are told from the run by LogId, which is the run id for a summary and the run id plus a pipe for a detail.
    [Fact]
    public void ADetailRowIsGroupedUnderItsRunAndDrawnAsPartOfIt()
    {
        const string RunId = "5c9a061a-0958-4d4e-87e9-2898908f931c";
        var at = DateTimeOffset.Parse("2026-09-21T01:43:00Z", CultureInfo.InvariantCulture);

        LogRow summary = LogRow.From(new LogEntry(at, RunId, "INFO", "ran over 1 owed row(s).", LogTypes.Extract, "extraction", "Ran"));
        LogRow node = LogRow.From(new LogEntry(at, RunId + "|node|01ce2dff|user", "INFO", "Node user (person) already existed", LogTypes.Extract, "node", "Reinforced"));

        // Grouped: both name the same run.
        Assert.Equal(RunId, summary.RunId);
        Assert.Equal(RunId, node.RunId);

        // And distinguished: only one of them is a detail of that run.
        Assert.False(summary.IsDetail);
        Assert.True(node.IsDetail);

        // The grouping is visible rather than merely known. A detail is indented under its run.
        Assert.StartsWith(" ", node.DisplayMessage, StringComparison.Ordinal);
        Assert.False(summary.DisplayMessage.StartsWith(" ", StringComparison.Ordinal));

        // An app row carries a plain Guid and must never be indented under anything.
        LogRow narration = LogRow.From(Entry(at, "INFO", "Deploy step finished", LogTypes.App));
        Assert.False(narration.IsDetail);

        // TWO DETAIL ROWS ARE TWO THINGS. Collapsing them would report a run as having done less than
        // it did, which is the opposite of what the detail rows are for.
        LogRow twin = LogRow.From(new LogEntry(at, RunId + "|node|01ce2dff|dogs", "INFO", "Node user (person) already existed", LogTypes.Extract, "node", "Reinforced"));
        Assert.False(node.CanAbsorb(twin));
    }

    // Every detail row of a run carries one timestamp to the tick, so sorting by time alone leaves their order to Kusto and a run can be narrated out of order.
    [Fact]
    public void TheThingsARunDidAreReadInTheOrderItDidThem()
    {
        var ranks = new[] { "read-transcript", "node", "edge", "discarded" }
            .Select(LogRow.ActivityRank)
            .ToList();

        Assert.Equal(ranks.OrderBy(rank => rank).ToList(), ranks);
        Assert.Equal(ranks.Distinct().Count(), ranks.Count);

        // An activity nobody has written yet sorts after the ones that exist rather than ahead of
        // them, so the next pipeline's rows land in a consistent place without this being rewritten.
        Assert.True(LogRow.ActivityRank("something-new") > ranks.Max());
    }

    // The timestamp column must be one format, readable the following morning, rather than milliseconds on one row and a range on the next.
    [Fact]
    public void EveryTimestampCarriesItsDateInOneFormat()
    {
        var at = DateTimeOffset.Parse("2026-09-21T01:43:11.269Z", CultureInfo.InvariantCulture);
        LogRow single = LogRow.From(Entry(at, "INFO", "ran", LogTypes.Extract));

        // yyyy-MM-dd HH:mm:ss zone, and no millisecond tail.
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} (CDT|CST)$", single.DisplayTimestamp);
        Assert.Equal(single.DisplayTimestamp, single.DisplayTimestampRange);

        // A collapsed row opens with the SAME full stamp, so the column reads as one system.
        var rows = CollapseRepeats(new[]
        {
            Entry(at,                "INFO", "nothing owed, nothing run", LogTypes.Extract),
            Entry(at.AddMinutes(-1), "INFO", "nothing owed, nothing run", LogTypes.Extract)
        });

        LogRow collapsed = Assert.Single(rows);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(\u2013| (CDT|CST) to \d{4}-\d{2}-\d{2} )\d{2}:\d{2}:\d{2} (CDT|CST)$", collapsed.DisplayTimestampRange);
        Assert.Contains("[x2]", collapsed.DisplayMessage, StringComparison.Ordinal);
        Assert.Contains("nothing owed, nothing run", collapsed.DisplayMessage, StringComparison.Ordinal);
    }

    // A range within one day says the day and the zone once; one across days, or across a change of zone, says both ends whole.
    [Theory]
    [InlineData("2026-12-06 14:20:49 CST", "2026-12-06 14:27:55 CST", "2026-12-06 14:20:49\u201314:27:55 CST")] // one day
    [InlineData("2026-12-05 23:59:10 CST", "2026-12-06 00:01:02 CST", "2026-12-05 23:59:10 CST to 2026-12-06 00:01:02 CST")] // across midnight
    [InlineData("2026-11-01 01:59:00 CDT", "2026-11-01 01:01:00 CST", "2026-11-01 01:59:00 CDT to 2026-11-01 01:01:00 CST")] // across the clock change
    public void A_collapsed_rows_range_says_its_day_and_zone_once(string from, string to, string shown)
        => Assert.Equal(shown, LogRow.TimestampRange(from, to));


    private static LogEntry Entry(DateTimeOffset at, string level, string message, string type)
        => new(at, Guid.NewGuid().ToString("N"), level, message, type);

    // The collapsing MainWindow.RebuildLogRows performs, repeated here because that method lives in a WinUI partial class the suite cannot link.
    private static List<LogRow> CollapseRepeats(IEnumerable<LogEntry> entries)
    {
        var collapsed = new List<LogRow>();
        LogRow? previous = null;

        foreach (var entry in entries)
        {
            LogRow row = LogRow.From(entry);

            if (previous != null && previous.CanAbsorb(row))
            {
                previous.Absorb(row);
                continue;
            }

            collapsed.Add(row);
            previous = row;
        }

        return collapsed;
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
