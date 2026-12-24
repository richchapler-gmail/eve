using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System;
using Xunit;
using maas.Data;
using maas.Diagnostics;

namespace maas.Tests;

// Every component has a Type of its own, and every line in a turn carries the turn's id and channel.
// See decision-logs-is-one-table-typed-by-a-row-value.
public class OneLogTests
{
    private sealed class CollectingSink : IAppLogSink
    {
        public List<LogEntry> Received { get; } = [];

        public Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
        {
            Received.AddRange(entries);
            return Task.CompletedTask;
        }
    }

    // Fails until told to stop, so a test can watch the log recover.
    private sealed class FailingThenWorkingSink : IAppLogSink
    {
        public bool Failing { get; set; } = true;

        public string Destination => "Azure Data Explorer";

        public Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
            => Failing ? throw new InvalidOperationException("down") : Task.CompletedTask;
    }

    // The log says where its lines go, so a line about the sink names the place it failed to reach.
    [Fact]
    public void TheSinkNamesItsOwnDestination()
    {
        var log = new AppLog();
        Assert.Equal("no log sink", log.SinkDestination);

        log.StreamTo(new FailingThenWorkingSink { Failing = false });
        Assert.Equal("Azure Data Explorer", log.SinkDestination);

        log.StreamTo(new CollectingSink());
        Assert.Equal("the log sink", log.SinkDestination);
    }

    // The footer's warning goes when a write succeeds again, so it does not outlive the cluster coming up.
    [Fact]
    public async Task AWriteThatSucceedsAfterAFailureRaisesRecovered()
    {
        var log = new AppLog();
        var sink = new FailingThenWorkingSink();
        int recovered = 0;
        log.SinkRecovered += (_, _) => recovered++;
        log.StreamTo(sink);

        log.Error("first", LogTypes.Windows);
        await log.DrainAsync();
        Assert.NotNull(log.LastSinkFailure);
        Assert.Equal(0, recovered);

        sink.Failing = false;
        await log.DrainAsync();

        Assert.Null(log.LastSinkFailure);
        Assert.Equal(1, recovered);
    }

    // Stored rows that say `app` read as windows; LogsTabTests covers the query asking for both spellings.
    [Fact]
    public void TheEightThousandRowsThatSayAppReadAsWindows()
        => Assert.Equal(LogTypes.Windows, LogVocabulary.Current("app"));

    // Rows written under a channel's old name still count under its new one, so Cost's history does not split.
    [Fact]
    public void TheLedgersOldSpellingsReadAsTheNewOnes()
    {
        Assert.Equal(CostChannels.Windows, CostChannelVocabulary.Current("desktop"));
        Assert.Equal(CostChannels.Windows, CostChannelVocabulary.Current("app"));
        Assert.Equal(CostChannels.Telephone, CostChannelVocabulary.Current("relay"));
    }

    // A value with no entry is already current and passes through, so a retired channel keeps its
    // name and adding a channel costs nothing here.
    [Fact]
    public void ACurrentChannelIsReturnedUnchanged()
    {
        Assert.Equal(CostChannels.RetiredUserDataFunction, CostChannelVocabulary.Current(CostChannels.RetiredUserDataFunction));
        Assert.Equal(string.Empty, CostChannelVocabulary.Current(null));
    }

    // Every phone row in the ledger says `relay`, so filtering on `telephone` would return nothing without complaining.
    [Fact]
    public void AQueryForTelephoneAsksForRelayToo()
    {
        string csl = CostQuery.Build("Costs", since: null, before: null, rowCount: 50, caller: null, channel: CostChannels.Telephone);

        Assert.Contains("\"telephone\"", csl, StringComparison.Ordinal);
        Assert.Contains("\"relay\"", csl, StringComparison.Ordinal);
    }

    // `Logs | where TranscriptId == '...'` is the query the two columns exist for, so a line inside a turn must carry both.
    [Fact]
    public async Task ALineLoggedInsideATurnCarriesTheTurnAndTheChannel()
    {
        var log = new AppLog();
        var sink = new CollectingSink();
        log.StreamTo(sink);

        using (AppLog.Turn(CostChannels.Windows, "turn-7"))
            log.Warn("the caller asked where they lived before Texas");

        await log.DrainAsync();

        var entry = Assert.Single(sink.Received);
        Assert.Equal("turn-7", entry.TurnId);
        Assert.Equal(CostChannels.Windows, entry.Channel);
    }

    // A line names what it came from: a call's or a request's own source inside its scope, the outer one again after a scope
    // that named none, and the process's own name outside every scope. A request carries the same source to the function app.
    [Fact]
    public async Task ALineNamesTheSourceInForce()
    {
        var log = new AppLog();
        var sink = new CollectingSink();
        log.StreamTo(sink);

        log.Warn("starting up");
        using (AppLog.From("+16822828423"))
        {
            log.Warn("the caller said hello");
            using (AppLog.From("  "))
                log.Warn("a request that named no source");

            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "https://eve.example/api/functions/enrich_prompt/invoke");
            maas.Providers.FunctionAppRoutes.NameSource(request);
            Assert.Equal("+16822828423", Assert.Single(request.Headers.GetValues(maas.Providers.FunctionAppRoutes.SourceHeader)));
        }

        await log.DrainAsync();

        Assert.Equal(
            [AppLog.HostSource, "+16822828423", "+16822828423"],
            sink.Received.Select(entry => entry.Source).ToArray());
    }

    // Empty is a deliberate statement that the row does not belong to a turn; guessing would pull unrelated rows into a whole-turn query.
    [Fact]
    public async Task ALineOutsideATurnCarriesNeither()
    {
        var log = new AppLog();
        var sink = new CollectingSink();
        log.StreamTo(sink);

        log.Warn("starting up");
        await log.DrainAsync();

        var entry = Assert.Single(sink.Received);
        Assert.Equal(string.Empty, entry.TurnId);
        Assert.Equal(string.Empty, entry.Channel);
    }

    // Enrich opens its own scope inside the turn's, so disposing must restore the previous turn and not clear it.
    [Fact]
    public async Task ANestedScopeRestoresTheOneOutsideIt()
    {
        var log = new AppLog();
        var sink = new CollectingSink();
        log.StreamTo(sink);

        using (AppLog.Turn(CostChannels.Windows, "outer"))
        {
            using (AppLog.Turn(CostChannels.Windows, "inner"))
                log.Warn("enriching");

            log.Warn("answering");
        }

        await log.DrainAsync();

        Assert.Equal("inner", sink.Received[0].TurnId);
        Assert.Equal("outer", sink.Received[1].TurnId);
    }

    // The explicit overload has to win over the ambient scope, because a step that went through a function is that function's line.
    [Fact]
    public async Task AnExplicitTypeBeatsTheAmbientScope()
    {
        var log = new AppLog();
        var sink = new CollectingSink();
        log.StreamTo(sink);

        using (AppLog.As(LogTypes.Deploy))
            log.Warn("Process function answered", LogTypes.Process);

        await log.DrainAsync();

        Assert.Equal(LogTypes.Process, Assert.Single(sink.Received).Type);
    }

    // The entry can carry a turn and the renderer can still drop it, which no in-memory test would see.
    [Fact]
    public void TheRenderedCommandCarriesTheChannelAndTheTurn()
    {
        var record = LogRecord.ForNarration(
            "log-1", DateTimeOffset.UnixEpoch, "INFO", "asked the graph", "conversation-1",
            LogTypes.Enrich, CostChannels.Windows, "turn-7");

        string command = KustoRowRenderer.RenderLogs([record], "Logs");

        Assert.Contains("Channel: string, TranscriptId: string", command, StringComparison.Ordinal);
        Assert.Contains("\"windows\"", command, StringComparison.Ordinal);
        Assert.Contains("\"turn-7\"", command, StringComparison.Ordinal);
    }

    // Deploy logs through the desktop's AppLog, so its scope must type its own lines and restore the outer
    // scope after a nested Windows one, or deploy lines drown out what the desktop said about a turn.
    [Fact]
    public async Task TheDeploysOwnReconnectLineIsStillTheDeploys()
    {
        var log = new AppLog();
        var sink = new CollectingSink();
        log.StreamTo(sink);

        using (AppLog.As(LogTypes.Deploy))
        {
            using (AppLog.As(LogTypes.Windows))
                log.Warn("Rebuilding runtime connections");

            log.Warn("Reconnected to deployment 20261012023100.");
        }

        log.Warn("Desktop work after deployment");
        await log.DrainAsync();

        Assert.Collection(sink.Received,
            entry => Assert.Equal(LogTypes.Windows, entry.Type),
            entry =>
            {
                Assert.Equal(LogTypes.Deploy, entry.Type);
                Assert.Equal("Reconnected to deployment 20261012023100.", entry.Message);
            },
            entry => Assert.Equal(LogTypes.Windows, entry.Type));
    }
}

// INFO is written only for the narrated Types (deploy, start, prepare); everything else is written at WARN or ERROR.
// The Logs tab also reads stored rows carrying the remembered LogId marker.
public sealed class NoInfoRowsTests
{
    // The severity gate on its own, where the Type is not known.
    [Fact]
    public void TheDesktopSeamDropsInfoAndKeepsEverythingElse()
    {
        Assert.False(LogLevels.IsWritten(LogLevels.Info));
        Assert.False(LogLevels.IsWritten("info"));
        Assert.False(LogLevels.IsWritten("  Info  "));

        Assert.True(LogLevels.IsWritten(LogLevels.Warn));
        Assert.True(LogLevels.IsWritten(LogLevels.Error));

        // AN UNKNOWN LEVEL IS WRITTEN. The cost of dropping a row that mattered is higher than the
        // cost of keeping one that did not, so only INFO - the one level named by the rule - is dropped.
        Assert.True(LogLevels.IsWritten("FATAL"));
        Assert.True(LogLevels.IsWritten(""));
        Assert.True(LogLevels.IsWritten(null));
    }

    // Deploy's narration is written at INFO because of its Type, and no other narrator's is.
    [Fact]
    public void DeploysNarrationIsWrittenAtInfoAndNobodyElsesIs()
    {
        Assert.True(LogLevels.IsWritten(LogLevels.Info, LogTypes.Deploy));
        Assert.True(LogLevels.IsWritten("info", "deploy"));
        Assert.True(LogLevels.IsWritten("  Info  ", "  Deploy  "));

        // One start row per launch, so a healthy start is distinguishable from a dead sink.
        Assert.True(LogLevels.IsWritten(LogLevels.Info, LogTypes.Start));

        // One enrich row per call, its time, read back as transcribe's per turn is; without it no call's time could be read.
        Assert.True(LogLevels.IsWritten(LogLevels.Info, LogTypes.Enrich));

        // The service's start and finished updates, and a scheduled run's report, are the only proof each happened, since neither fails when it works.
        Assert.True(LogLevels.IsWritten(LogLevels.Info, LogTypes.Service));
        Assert.True(LogLevels.IsWritten(LogLevels.Info, LogTypes.Scheduled));

        // Every other narrator's INFO still stops here. The relay and the desktop's own voice are
        // named explicitly because those are the two that narrate most.
        foreach (string type in new[]
        {
            LogTypes.Windows, LogTypes.Telephone, LogTypes.Process,
            LogTypes.Learn, LogTypes.Complete, LogTypes.Probe, LogTypes.Extract, LogTypes.LearnSuperseded,
        })
        {
            Assert.False(
                LogLevels.IsWritten(LogLevels.Info, type),
                $"'{type}' is writing INFO rows, and only LogLevels.NarratedTypes may.");
        }

        // A deploy row that is a real failure is still written on severity alone, so the Type is
        // never the thing that keeps an error out.
        Assert.True(LogLevels.IsWritten(LogLevels.Error, LogTypes.Deploy));
        Assert.True(LogLevels.IsWritten(LogLevels.Warn, LogTypes.Windows));
    }

    // The function app has no screen, so a line it says at INFO of a Type not narrated is said to nobody: every Type it says one at reaches the sink.
    [Fact]
    public async Task EveryTypeTheFunctionAppNarratesReachesTheSink()
    {
        string[] narrated = [LogTypes.Function, LogTypes.Import, LogTypes.Prepare, LogTypes.Trial];
        var log = new AppLog();
        var sink = new Collecting();

        foreach (string type in narrated)
            log.Info(type, type);
        log.StreamTo(sink);
        await log.DrainAsync();

        Assert.Equal(narrated, sink.Received.Select(entry => entry.Type));
    }

    // THE READ SIDE. Writing the rows is half of it; the Logs tab has to ask for them, above the take,
    // or a page of 200 comes back as the two that happened to be warnings.
    [Fact]
    public void TheLogsTabKeepsHistoricalRememberedRowsAndCurrentNarration()
    {
        string csl = LogQuery.Build(EveTables.Logs, type: null, before: null, rowCount: 200);

        Assert.Contains("tolower(Level) in (\"error\", \"warn\")", csl, StringComparison.Ordinal);
        Assert.Contains($"tolower(Type) in ({string.Join(", ", LogLevels.NarratedTypes.Select(type => $"\"{type}\""))})", csl, StringComparison.Ordinal);
        Assert.Contains($"LogId contains \"{LogMarkers.Remembered}\"", csl, StringComparison.Ordinal);

        // The predicate is one clause, above the take, or the paging cursor stalls.
        Assert.True(
            csl.IndexOf("tolower(Type) in", StringComparison.Ordinal) < csl.IndexOf("| take", StringComparison.Ordinal),
            "The level and type filter has to sit above the take.");

        // Stored `app` rows mix deploy and desktop INFO, so admitting that spelling would admit every
        // stored desktop INFO row this filter exists to keep out.
        Assert.DoesNotContain($"'{LogTypes.WindowsSuperseded}'", csl, StringComparison.Ordinal);
    }

    private sealed class Collecting : IAppLogSink
    {
        public List<LogEntry> Received { get; } = [];

        public Task WriteAsync(IReadOnlyList<LogEntry> entries, CancellationToken cancellationToken)
        {
            Received.AddRange(entries);
            return Task.CompletedTask;
        }
    }

}

// The log row the Event Hub carries to Azure Data Explorer.
public class EventHubLogRowTests
{
    // The row Azure Data Explorer ingests into Logs, column by column; identity mapping means a renamed property silently stops populating a column.
    [Fact]
    public void ANarratedLineBecomesARowOfLogs()
    {
        var entry = new LogEntry(
            new DateTimeOffset(2026, 9, 27, 4, 14, 20, TimeSpan.Zero),
            "abc123",
            "ERROR",
            "asked the graph",
            LogTypes.Windows,
            Activity: "",
            Outcome: "",
            Channel: CostChannels.Windows,
            TurnId: "turn-1");

        var row = EventHubAppLogSink.ToCapture(entry, "conversation-9");

        Assert.Equal("abc123", row.LogId);
        Assert.Equal(entry.Timestamp, row.Timestamp);
        Assert.Equal(LogTypes.Windows, row.Type);
        Assert.Equal("ERROR", row.Level);
        Assert.Equal("asked the graph", row.Message);
        Assert.Equal("conversation-9", row.ConversationId);
        Assert.Equal(CostChannels.Windows, row.Channel);
        Assert.Equal("turn-1", row.TranscriptId);

        // EMPTY RATHER THAN NULL for what narration never carried, which is the rule the rest of the
        // Logs spine already follows.
        Assert.Equal(string.Empty, row.Reason);
        Assert.Equal(string.Empty, row.ExchangeId);
        Assert.Equal(0, row.DurationMs);
    }

    // THE COLUMN NAMES ARE THE TEST. A LogCapture serialized with a renamed or camel-cased property
    // lands in a table that has no such column, and ingestion drops it without complaint.
    [Fact]
    public void TheLogRowSerializesUnderTheLogsColumnNames()
    {
        var row = new LogCapture(
            "id", DateTimeOffset.UnixEpoch, "windows", "", "", "INFO",
            "conversation", "", "message", "", 0, "windows", "turn", "+16822828423");

        var json = JsonSerializer.SerializeToNode(row) as JsonObject;
        Assert.NotNull(json);

        foreach (string column in new[]
        {
            "LogId", "Timestamp", "Type", "Activity", "Outcome", "Level",
            "ConversationId", "ExchangeId", "Message", "Reason", "DurationMs", "Channel", "TranscriptId", "Source"
        })
        {
            Assert.True(json!.ContainsKey(column), $"LogCapture must serialize a {column} property.");
        }
    }
}
