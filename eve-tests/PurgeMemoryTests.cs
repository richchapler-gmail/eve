using System;
using System.Linq;
using maas.Functions;
using Xunit;

namespace maas.Tests;

// The purge pieces on their own: a trial's purge step sends Transcripts and Graph, each shared-purge function sends its own kind alone, and the desktop reads what came back.
public sealed class PurgeMemoryTests
{
    // A trial's purge sends exactly the shared purge's commands in their order, so it empties what the Purge page would and nothing more.
    [Fact]
    public async Task ItSendsTheMemoryCommandsInOrderAndNothingElse()
    {
        var sent = new List<string>();
        var outcome = await new PurgeMemory((command, _) => { sent.Add(command); return Task.CompletedTask; }).PurgeAsync(maas.Purge.PurgeWhose.Everyone, CancellationToken.None);

        var expected = maas.Purge.PurgeRecordedData.Commands(PurgeMemory.Groups).Select(command => command.Command).ToArray();
        Assert.Equal(expected, sent);
        Assert.Equal(expected, outcome.Sent.Select(item => item.Command));
        Assert.Empty(outcome.Failures);
        Assert.False(outcome.WaitingOnTheView);
    }

    // Without a sender the purge says so and sends nothing, so a trial never believes memory was emptied when it was not.
    [Fact]
    public async Task WithoutAWayToSendItSaysSoAndSendsNothing()
    {
        var outcome = await new PurgeMemory(null).PurgeAsync(maas.Purge.PurgeWhose.Everyone, CancellationToken.None);

        Assert.Empty(outcome.Sent);
        Assert.Equal("the function app was built without a purge, so this step cannot empty anything", Assert.Single(outcome.Failures));
    }

    // Only the materialized view behind is worth trying again; any other refusal is the purge failing.
    [Theory]
    [InlineData(true)] // every failure is the view not caught up
    [InlineData(false)] // a refusal of another kind beside it
    public void WaitingOnTheViewIsOnlyWhenEveryFailureIsTheView(bool onlyTheView)
    {
        const string viewFailure = "Transcripts: the delete conflicts with materialized view NodeFirstAndLastSeen";
        var failures = onlyTheView ? new[] { viewFailure } : new[] { viewFailure, "Logs: Forbidden" };

        Assert.Equal(onlyTheView, new PurgeOutcome([], failures).WaitingOnTheView);
    }

    // shared-purge-transcripts and shared-purge-graph each empty their own kind and nothing else, and answer with what they sent.
    [Theory]
    [InlineData("transcripts")] // what each turn said and ran on, never the graph
    [InlineData("graph")] // the nouns, links and their view, never the turns
    public async Task SharedPurgeTranscriptsAndGraphSendTheirOwnCommandsAlone(string kind)
    {
        var sent = new List<string>();
        var entryPoints = new SharedPurgeEntryPoints((command, _) => { sent.Add(command); return Task.CompletedTask; });
        var group = kind == "transcripts" ? maas.Purge.PurgeRecordedData.Transcripts : maas.Purge.PurgeRecordedData.Graph;
        var output = kind == "transcripts"
            ? await entryPoints.PurgeTranscriptsAsync(new System.Text.Json.Nodes.JsonObject { ["everyone"] = true }, CancellationToken.None)
            : await entryPoints.PurgeGraphAsync(new System.Text.Json.Nodes.JsonObject { ["everyone"] = true }, CancellationToken.None);

        var expected = maas.Purge.PurgeRecordedData.Commands([group]).Select(command => command.Command).ToArray();
        Assert.Equal(expected, sent);
        Assert.Equal(expected.Length, output["sent"]!.AsArray().Count);
        Assert.Empty(output["failures"]!.AsArray());
        Assert.Equal($"shared-purge-{kind}", kind == "transcripts" ? SharedPurgeEntryPoints.PurgeTranscriptsFunctionName : SharedPurgeEntryPoints.PurgeGraphFunctionName);
    }

    // An erase the backup outlives says so in its answer, or the person would take their words for gone.
    [Theory]
    [InlineData("transcripts", true)] // a kind the export copies every hour
    [InlineData("graph", true)] // what was made from the turns, copied too
    [InlineData("scheduled", true)] // no table of its own named, and turns that were copied
    [InlineData("logs", false)] // the kind it leaves out, so nothing is claimed of it
    public async Task AnEraseSaysWhatTheBackupStillHolds(string kind, bool kept)
    {
        var entryPoints = new SharedPurgeEntryPoints((_, _) => Task.CompletedTask);

        var answer = await entryPoints.PurgeDataAsync(new System.Text.Json.Nodes.JsonObject { ["kind"] = kind, ["everyone"] = true }, CancellationToken.None);

        Assert.Equal(kept, answer["keptInBackup"]?.GetValue<string>().StartsWith("The hourly backup keeps its copy", StringComparison.Ordinal) ?? false);
    }

    // purge_data empties the one kind it is given, by name in any case, and refuses a kind it does not know without sending anything.
    [Theory]
    [InlineData("Graph", "Graph")] // a kind by its name, another case
    [InlineData("logs", "Logs")] // a kind as a tool argument spells it
    [InlineData("memories", null)] // no such kind
    public async Task PurgeDataEmptiesTheKindItIsGiven(string kind, string? group)
    {
        var sent = new List<string>();
        var entryPoints = new SharedPurgeEntryPoints((command, _) => { sent.Add(command); return Task.CompletedTask; });
        var body = new System.Text.Json.Nodes.JsonObject { ["kind"] = kind, ["everyone"] = true };
        if (group is null)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => entryPoints.PurgeDataAsync(body, CancellationToken.None));
            Assert.Empty(sent);
            return;
        }
        await entryPoints.PurgeDataAsync(body, CancellationToken.None);
        Assert.Equal(maas.Purge.PurgeRecordedData.Commands([maas.Purge.PurgeRecordedData.GroupNamed(group)!]).Select(command => command.Command), sent);
    }

    // The route sits beside the other routes on the same function app, so the desktop needs no new setting.
    // shared-purge-logs and shared-purge-costs each empty their own one table and nothing else.
    [Theory]
    [InlineData("logs")] // the record of what went wrong
    [InlineData("costs")] // what each transcript cost
    public async Task SharedPurgeLogsAndCostsSendTheirOwnCommandsAlone(string kind)
    {
        var sent = new List<string>();
        var entryPoints = new SharedPurgeEntryPoints((command, _) => { sent.Add(command); return Task.CompletedTask; });
        var group = kind == "logs" ? maas.Purge.PurgeRecordedData.Logs : maas.Purge.PurgeRecordedData.Costs;
        if (kind == "logs")
            await entryPoints.PurgeLogsAsync(new System.Text.Json.Nodes.JsonObject { ["everyone"] = true }, CancellationToken.None);
        else
            await entryPoints.PurgeCostsAsync(new System.Text.Json.Nodes.JsonObject { ["everyone"] = true }, CancellationToken.None);

        Assert.Equal(maas.Purge.PurgeRecordedData.Commands([group]).Select(command => command.Command), sent);
        Assert.Equal($"shared-purge-{kind}", kind == "logs" ? SharedPurgeEntryPoints.PurgeLogsFunctionName : SharedPurgeEntryPoints.PurgeCostsFunctionName);
    }

    // Rejected reads what the capture rule would not give now, deletes each noun with every edge that touches it and each rejected label's edges,
    // then the view's nouns no node holds; the rule is everyone's, so it runs the same when the gateway names the asking person.
    [Fact]
    public async Task RejectedDeletesWhatTheCaptureRuleWouldNotTakeWhoeverAsks()
    {
        var sent = new List<string>();
        var queries = new List<string>();
        var purge = new PurgeMemory(
            (command, _) => { sent.Add(command); return Task.CompletedTask; },
            [maas.Purge.PurgeRecordedData.Rejected],
            (query, _) =>
            {
                queries.Add(query);
                IReadOnlyList<string> ids = query == maas.Purge.PurgeRecordedData.RejectedNodesQuery ? ["think"]
                    : query == maas.Purge.PurgeRecordedData.RejectedEdgeTypesQuery ? ["and"]
                    : ["think"];
                return Task.FromResult(ids);
            });

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Empty(outcome.Failures);
        Assert.Equal([maas.Purge.PurgeRecordedData.RejectedNodesQuery, maas.Purge.PurgeRecordedData.RejectedEdgeTypesQuery, maas.Purge.PurgeRecordedData.OrphanedNodesQuery], queries);
        Assert.Equal(
            [
                ".delete table Nodes records <| Nodes | where NodeId in (\"think\")",
                ".delete table Edges records <| Edges | where SourceId in (\"think\") or TargetId in (\"think\")",
                ".delete table Edges records <| Edges | where Type in (\"and\")",
                ".delete materialized-view NodeFirstAndLastSeen records <| NodeFirstAndLastSeen | where Id in (\"think\")",
            ],
            sent);
        Assert.Contains("fnNodesFromTranscripts()", maas.Purge.PurgeRecordedData.RejectedNodesQuery, StringComparison.Ordinal);
    }

    // ---- the old reports of scheduled runs -----------------------------------------------------------

    private static (PurgeMemory Purge, List<string> Sent) ScheduledPurge(IReadOnlyList<string> turns, string? refusedCommandStart = null)
    {
        var sent = new List<string>();
        var purge = new PurgeMemory(
            (command, _) =>
            {
                sent.Add(command);
                return refusedCommandStart is not null && command.StartsWith(refusedCommandStart, StringComparison.Ordinal)
                    ? throw new InvalidOperationException("refused")
                    : Task.CompletedTask;
            },
            [maas.Purge.PurgeRecordedData.Scheduled],
            (query, _) => Task.FromResult<IReadOnlyList<string>>(query == maas.Purge.PurgeRecordedData.ScheduledTurnsQuery ? turns : ["hourly"]));
        return (purge, sent);
    }

    // Every report is kept in Logs before anything goes; then Silver and Gold made from these turns alone, each turn table with Transcripts
    // last, then the nouns no remaining node holds; the rule is everyone's, so it runs the same when the gateway names the asking person.
    [Fact]
    public async Task ScheduledCopiesTheReportsToLogsBeforeDeletingTheirTurns()
    {
        var (purge, sent) = ScheduledPurge(["t1", "t2"]);

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Empty(outcome.Failures);
        Assert.Equal(maas.Purge.PurgeRecordedData.CopyScheduledToLogsCommand, sent[0]);
        Assert.Equal(
            maas.Purge.PurgeRecordedData.ScheduledCommands(["t1", "t2"]).Select(command => command.Command)
                .Append(".delete materialized-view NodeFirstAndLastSeen records <| NodeFirstAndLastSeen | where Id in (\"hourly\")"),
            sent.Skip(1));
        Assert.StartsWith(".delete table Transcripts records", sent[^2], StringComparison.Ordinal);
        Assert.DoesNotContain(sent, command => command.StartsWith(".delete table Logs", StringComparison.Ordinal) || command.StartsWith(".delete table Costs", StringComparison.Ordinal));
    }

    // A Silver or Gold row is taken only when every turn it stands on is a scheduled run's, so one also made from the person's words stays.
    [Fact]
    public void ScheduledTakesADistilledRowOnlyWhenEveryTurnBehindItGoes()
    {
        var commands = maas.Purge.PurgeRecordedData.ScheduledCommands(["t1"]).Select(command => command.Command).ToArray();

        Assert.Equal(
            ".delete table SilverChunks records <| SilverChunks | where array_length(TranscriptIds) > 0 and array_length(set_difference(TranscriptIds, dynamic([\"t1\"]))) == 0",
            commands[0]);
    }

    // A refused copy deletes nothing, so no report is lost; no report left sends nothing at all.
    [Theory]
    [InlineData(true)] // the copy to Logs is refused
    [InlineData(false)] // no scheduled run's turn is left
    public async Task ScheduledDeletesNothingUnlessTheReportsAreKept(bool copyRefused)
    {
        var (purge, sent) = ScheduledPurge(copyRefused ? ["t1"] : [], copyRefused ? ".set-or-append" : null);

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Everyone, CancellationToken.None);

        Assert.DoesNotContain(sent, command => command.StartsWith(".delete", StringComparison.Ordinal));
        if (copyRefused)
            Assert.EndsWith("nothing was deleted, so no report was lost", Assert.Single(outcome.Failures), StringComparison.Ordinal);
        else
            Assert.Empty(sent);
    }

    // purge_data's kind scheduled reaches the scheduled purge whoever the body names, since the gateway always names the asking person.
    [Fact]
    public async Task PurgeDataScheduledIgnoresWhoseTheBodyNames()
    {
        var sent = new List<string>();
        var entryPoints = new SharedPurgeEntryPoints(
            (command, _) => { sent.Add(command); return Task.CompletedTask; },
            (query, _) => Task.FromResult<IReadOnlyList<string>>(query == maas.Purge.PurgeRecordedData.ScheduledTurnsQuery ? ["t1"] : []));

        await entryPoints.PurgeDataAsync(new System.Text.Json.Nodes.JsonObject { ["kind"] = "scheduled", ["userId"] = "ash" }, CancellationToken.None);

        Assert.Equal(maas.Purge.PurgeRecordedData.CopyScheduledToLogsCommand, sent[0]);
    }

    // ---- one user's rows ---------------------------------------------------------------------------

    private static (PurgeMemory Purge, List<string> Sent, List<string> Queries) OneUserPurge(
        IReadOnlyList<maas.Purge.PurgeGroup> groups, IReadOnlyList<string> turns, IReadOnlyList<string>? orphaned = null, IReadOnlyList<string>? unheld = null)
    {
        var sent = new List<string>();
        var queries = new List<string>();
        var purge = new PurgeMemory(
            (command, _) => { sent.Add(command); return Task.CompletedTask; },
            groups,
            (query, _) =>
            {
                queries.Add(query);
                return Task.FromResult<IReadOnlyList<string>>(query == maas.Purge.PurgeRecordedData.OrphanedNodesQuery ? orphaned ?? []
                    : query == maas.Purge.PurgeRecordedData.UnheldTextsQuery ? unheld ?? []
                    : turns);
            });
        return (purge, sent, queries);
    }

    // Transcripts and Graph for one user read their turns and the prompts kept before any answer, delete those turns' rows table by table with the two that say whose they are last, then the nouns no one else
    // said, then the texts kept for speed that no turn's nouns hold any more, by hash.
    [Fact]
    public async Task AUsersTranscriptsAndGraphPurgeDeletesTheirTurnsWithTranscriptsLastAndThenTheirNouns()
    {
        var (purge, sent, queries) = OneUserPurge([maas.Purge.PurgeRecordedData.Transcripts, maas.Purge.PurgeRecordedData.Graph], ["turn-1", "turn-2"], ["dog"], ["a1b2"]);

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Empty(outcome.Failures);
        Assert.Equal([maas.Purge.PurgeRecordedData.UserTurnsQuery("ash"), maas.Purge.PurgeRecordedData.OrphanedNodesQuery, maas.Purge.PurgeRecordedData.UnheldTextsQuery], queries);
        Assert.Equal(
            [
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.TranscriptId) in (\"turn-1\", \"turn-2\") or tostring(Record.TurnId) in (\"turn-1\", \"turn-2\")",
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.RecordKind) == 'packedprompt' and tostring(Record.UserId) == \"ash\"",
                ".delete table TurnConfigurations records <| TurnConfigurations | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table Chunks records <| Chunks | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table SilverChunks records <| SilverChunks | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table SilverQuarantine records <| SilverQuarantine | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table GoldChunks records <| GoldChunks | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table GoldComparisons records <| GoldComparisons | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table PromptSteps records <| PromptSteps | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table Nodes records <| Nodes | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table NodeVerdicts records <| NodeVerdicts | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table BronzeNodes records <| BronzeNodes | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table BronzeEdges records <| BronzeEdges | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table SilverNodes records <| SilverNodes | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table SilverEdges records <| SilverEdges | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table GoldNodes records <| GoldNodes | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table GoldEdges records <| GoldEdges | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table Edges records <| Edges | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table TranscriptEntities records <| TranscriptEntities | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table PackedPrompts records <| PackedPrompts | where UserId == \"ash\"",
                ".delete table Transcripts records <| Transcripts | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete materialized-view NodeFirstAndLastSeen records <| NodeFirstAndLastSeen | where Id in (\"dog\")",
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.RecordKind) == 'entityvector'",
                ".delete table EntityVectors records <| EntityVectors | where hash_sha256(Entity) in (\"a1b2\")"
            ],
            sent);
    }

    // Graph alone for one user prunes the view after its rows go; Transcripts alone leaves the graph and the view as they are.
    [Theory]
    [InlineData("graph", "Nodes,NodeVerdicts,BronzeNodes,BronzeEdges,SilverNodes,SilverEdges,GoldNodes,GoldEdges,Edges,TranscriptEntities,NodeFirstAndLastSeen,EventHubRecords,EntityVectors")] // the graph, the verdicts on its words, the nodes made from it and its entities, then the vectors nothing holds any more
    [InlineData("transcripts", "EventHubRecords,EventHubRecords,TurnConfigurations,Chunks,SilverChunks,SilverQuarantine,GoldChunks,GoldComparisons,PromptSteps,PackedPrompts,Transcripts,EventHubRecords,EntityVectors")] // the turns, their chunks, the Silver, quarantined and Gold chunks made from them, what Gold was compared with, what each prompt did to them, the prompts packed for them, the sentences kept for speed, and nothing of the graph
    public async Task AUsersGraphAndTranscriptsGoApart(string kind, string tables)
    {
        var group = kind == "graph" ? maas.Purge.PurgeRecordedData.Graph : maas.Purge.PurgeRecordedData.Transcripts;
        var (purge, sent, _) = OneUserPurge([group], ["turn-1"], ["dog"], ["a1b2"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Equal(tables.Split(','), sent.Select(command => command.Split(' ')[2]));
    }

    // Logs for one user go by turn.
    [Fact]
    public async Task AUsersLogsPurgeDeletesOnlyTheirLoggedTurns()
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], ["turn-1"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Equal(["Logs"], sent.Select(command => command.Split(' ')[2]));
        Assert.All(sent, command => Assert.EndsWith("TranscriptId in (\"turn-1\")", command));
    }

    // A chat that never called send_event leaves packed prompts, their sentences kept for speed and no turn, so those are erased all the same, and
    // no noun is searched for; Costs is left out because it is refused for one user.
    [Fact]
    public async Task AUserWithNoTurnsStillLosesTheirPackedPromptsAndTheSentencesKeptForSpeed()
    {
        var (purge, sent, queries) = OneUserPurge(maas.Purge.PurgeRecordedData.Groups.Where(group => group.ByUser).ToArray(), []);

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("nobody"), CancellationToken.None);

        Assert.Equal(
            [
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.RecordKind) == 'packedprompt' and tostring(Record.UserId) == \"nobody\"",
                ".delete table PackedPrompts records <| PackedPrompts | where UserId == \"nobody\"",
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.RecordKind) == 'entityvector'"
            ],
            sent);
        Assert.Empty(outcome.Failures);
        Assert.DoesNotContain(maas.Purge.PurgeRecordedData.OrphanedNodesQuery, queries);
    }

    // A trial purges its made-up users after every run and the next run asks the same questions, so their sentences stay rather than being embedded again.
    [Fact]
    public async Task ATrialsPurgeLeavesTheSentencesKeptForSpeed()
    {
        var (purge, sent, queries) = OneUserPurge(PurgeMemory.Groups, ["turn-1"], [], ["a1b2"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.UsersStartingWith("tr-1a2b"), CancellationToken.None);

        Assert.DoesNotContain(maas.Purge.PurgeRecordedData.UnheldTextsQuery, queries);
        Assert.DoesNotContain(sent, command => command.Contains("EntityVectors", StringComparison.Ordinal) || command.Contains("entityvector", StringComparison.Ordinal));
    }

    // Packed prompts go by the person alone, so each choice of whose must take its own and never the rest.
    [Theory]
    [InlineData(false, true, "UserId startswith \"ash\"")] // a trial's users, by the start of their id
    [InlineData(true, false, "isnotempty(UserId) and UserId != \"ash\"")] // everyone but one user, whose prompts stay
    public void PackedPromptsGoByWhoseTheyAre(bool except, bool startsWith, string predicate)
        => Assert.Equal(predicate, maas.Purge.PurgeRecordedData.PersonPredicate(maas.Data.EveTables.PackedPrompts, new maas.Purge.PurgeWhose("ash", except, startsWith)));

    // A table a purge for fewer than everyone cannot reach is a failure by its name, never skipped, or the page would say erased of rows that stay.
    [Theory]
    [InlineData(false)] // one user's rows
    [InlineData(true)] // everyone's but one user's
    public async Task AChosenTableThatCannotBeReachedIsAFailureByName(bool except)
    {
        var (purge, _, _) = OneUserPurge([new maas.Purge.PurgeGroup("New", "a kind added without saying whose its rows are", ["NewTable"])], ["turn-1"]);

        var outcome = await purge.PurgeAsync(new maas.Purge.PurgeWhose("ash", except), CancellationToken.None);

        Assert.Equal("NewTable: nothing says whose its rows are, so none of them were erased", Assert.Single(outcome.Failures));
    }

    // A read that fails is said, or a purge that found nothing to erase would look like one that erased everything.
    [Theory]
    [InlineData("turns", "reading ash's turns: unreachable")] // the turns cannot be read, so nothing is sent
    [InlineData("nouns", "finding the nouns only ash said: unreachable")] // the rows went, and the nouns left behind cannot be read
    [InlineData("sentences", "finding the sentences kept for speed: unreachable")] // the rows went, and the sentences left behind cannot be read
    public async Task AReadThatFailsIsSaidRatherThanAnsweredClean(string unreadable, string failure)
    {
        var sent = new List<string>();
        var purge = new PurgeMemory(
            (command, _) => { sent.Add(command); return Task.CompletedTask; },
            [maas.Purge.PurgeRecordedData.Graph],
            (query, _) => unreadable == (query == maas.Purge.PurgeRecordedData.OrphanedNodesQuery ? "nouns" : query == maas.Purge.PurgeRecordedData.UnheldTextsQuery ? "sentences" : "turns")
                ? throw new InvalidOperationException("unreachable")
                : Task.FromResult<IReadOnlyList<string>>(["turn-1"]));

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Equal(failure, Assert.Single(outcome.Failures));
        Assert.Equal(unreadable != "turns", sent.Count > 0);
    }

    // A command names at most TurnsPerCommand turns, so a long history is split rather than sent as one oversized command.
    [Theory]
    [InlineData(500, 1)] // exactly one command's worth
    [InlineData(501, 2)] // one turn over
    public async Task AUsersTurnsAreSplitAcrossCommands(int turns, int commands)
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], Enumerable.Range(0, turns).Select(n => $"t{n}").ToArray());

        await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Equal(commands, sent.Count);
    }

    // A trial's purge finds every user its id begins, the trial's persona and each benchmark question's user, and deletes only their turns.
    [Fact]
    public async Task ATrialsPurgeDeletesOnlyTheUsersItsIdBegins()
    {
        var (purge, sent, queries) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], ["turn-1"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.UsersStartingWith("tr-1a2b"), CancellationToken.None);

        Assert.Equal("union (Transcripts | where iff(isempty(UserId), tostring(Payload.UserId), UserId) startswith \"tr-1a2b\" | project TranscriptId), (PackedPrompts | where UserId startswith \"tr-1a2b\" and isnotempty(TranscriptId) | project TranscriptId) | summarize by Id = TranscriptId", Assert.Single(queries));
        Assert.All(sent, command => Assert.StartsWith(".delete table", command));
    }

    // A user id is quoted, so one with a quote in it cannot end the literal.
    [Fact]
    public void AUsersTurnsAreFoundByTheirQuotedId()
        => Assert.Equal("union (Transcripts | where (UserId == \"o'brien\" or (isempty(UserId) and tostring(Payload.UserId) == \"o'brien\")) | project TranscriptId), (PackedPrompts | where UserId == \"o'brien\" and isnotempty(TranscriptId) | project TranscriptId) | summarize by Id = TranscriptId",
            maas.Purge.PurgeRecordedData.UserTurnsQuery("o'brien"));

    // A function app built without a way to read transcripts says so rather than purging everyone instead.
    [Fact]
    public async Task WithoutAWayToReadTurnsAUsersPurgeSendsNothing()
    {
        var sent = new List<string>();
        var outcome = await new PurgeMemory((command, _) => { sent.Add(command); return Task.CompletedTask; }).PurgeAsync(maas.Purge.PurgeWhose.Only("ash"), CancellationToken.None);

        Assert.Empty(sent);
        Assert.Equal("the function app was built without a way to read transcripts, so one user's rows cannot be found", Assert.Single(outcome.Failures));
    }

    // The shared functions read whose rows from the body; a field that is not a non-empty string is not there.
    [Theory]
    [InlineData("""{"everyone":true}""", null, false)] // everyone, said on purpose
    [InlineData("""{"userId":" ash "}""", "ash", false)] // one user, trimmed
    [InlineData("""{"exceptUserId":"ash"}""", "ash", true)] // everyone but one user
    [InlineData("""{"userId":"ann","exceptUserId":"ash"}""", "ash", true)] // both: the narrower loss wins
    [InlineData("""{"userIdStartsWith":"tr-"}""", "tr-", false, true)] // every user whose id begins with it: every trial user
    [InlineData("""{"userId":"ann","userIdStartsWith":"tr-"}""", "tr-", false, true)] // a prefix and one user: the prefix, as the page sends one field
    public void TheSharedFunctionsReadWhoseRowsFromTheBody(string body, string? userId, bool except, bool startsWith = false)
        => Assert.Equal(userId is null ? maas.Purge.PurgeWhose.Everyone : new maas.Purge.PurgeWhose(userId, except, startsWith),
            SharedPurgeEntryPoints.WhoseOf(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()));

    // A body that names no one purges nothing, so a forgotten field never empties every user's rows.
    [Theory]
    [InlineData("""{}""")] // nothing named
    [InlineData("""{"userId":"  "}""")] // a blank user
    [InlineData("""{"userId":42}""")] // a user that is not a string
    [InlineData("""{"everyone":false}""")] // everyone, declined
    public void APurgeNamingNoOneIsRefused(string body)
        => Assert.Throws<ArgumentException>(() => SharedPurgeEntryPoints.WhoseOf(System.Text.Json.Nodes.JsonNode.Parse(body)!.AsObject()));

    // All users but me deletes every turn's rows except mine, one command a table, keeping rows tied to no turn.
    [Fact]
    public async Task AllUsersButMeKeepsMyTurnsAndRowsTiedToNoTurn()
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Graph, maas.Purge.PurgeRecordedData.Logs], ["mine"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.AllBut("ash"), CancellationToken.None);

        Assert.Equal(
            [
                ".delete table Nodes records <| Nodes | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table NodeVerdicts records <| NodeVerdicts | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table BronzeNodes records <| BronzeNodes | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table BronzeEdges records <| BronzeEdges | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table SilverNodes records <| SilverNodes | where array_length(set_difference(TranscriptIds, dynamic([\"mine\"]))) > 0",
                ".delete table SilverEdges records <| SilverEdges | where array_length(set_difference(TranscriptIds, dynamic([\"mine\"]))) > 0",
                ".delete table GoldNodes records <| GoldNodes | where array_length(set_difference(TranscriptIds, dynamic([\"mine\"]))) > 0",
                ".delete table GoldEdges records <| GoldEdges | where array_length(set_difference(TranscriptIds, dynamic([\"mine\"]))) > 0",
                ".delete table Edges records <| Edges | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table TranscriptEntities records <| TranscriptEntities | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table Logs records <| Logs | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.RecordKind) == 'entityvector'"
            ],
            sent);
    }

    // All users but me, when I have no turns, still deletes every other turn's rows rather than nothing.
    [Fact]
    public async Task AllUsersButMeWithNoTurnsOfMineDeletesEveryTurn()
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], []);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.AllBut("ash"), CancellationToken.None);

        Assert.Equal(".delete table Logs records <| Logs | where isnotempty(TranscriptId)", Assert.Single(sent));
    }

    // Costs are everyone's, so a purge of them for any narrower choice is refused and sends nothing.
    [Theory]
    [InlineData(false)] // one user
    [InlineData(true)] // everyone but one user
    public async Task CostsAreNeverPurgedForFewerThanEveryone(bool except)
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Costs], ["turn-1"]);

        var outcome = await purge.PurgeAsync(new maas.Purge.PurgeWhose("ash", except), CancellationToken.None);

        Assert.Empty(sent);
        Assert.Equal("Costs is only emptied for all users, so nothing was purged for fewer", Assert.Single(outcome.Failures));
    }

    // shared-purge-transcripts with a user deletes that user's rows rather than clearing the tables.
    [Fact]
    public async Task SharedPurgeTranscriptsWithAUserDeletesRatherThanClears()
    {
        var sent = new List<string>();
        await new SharedPurgeEntryPoints(
                (command, _) => { sent.Add(command); return Task.CompletedTask; },
                (_, _) => Task.FromResult<IReadOnlyList<string>>(["turn-1"]))
            .PurgeTranscriptsAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "ash" }, CancellationToken.None);

        Assert.NotEmpty(sent);
        Assert.All(sent, command => Assert.StartsWith(".delete ", command));
    }

    // A turn summarized again is read from its last summarizing alone, since every rewrite carries the turn's own time as Created.
    [Fact]
    public void ChunksAreReadFromEachTurnsLastSummarizing()
    {
        string rows = maas.Data.Chunks.LatestWrite("Mine");
        Assert.Equal("Mine | join kind=inner (Mine | summarize LastWritten = max(Written), LastWrite = max(Write) by UserId, TranscriptId) on UserId, TranscriptId"
            + " | where iff(coalesce(LastWrite, 0) > 0, Write == LastWrite, isnull(LastWritten) or Written >= LastWritten - 10m)", rows);
    }
}
