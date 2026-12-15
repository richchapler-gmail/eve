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

    // The desktop reads the invoke envelope: what each command emptied, each failure, and a failed or unreadable answer as one failure.
    [Theory]
    [InlineData("""{"status":"Succeeded","output":{"sent":[{"description":"Transcripts","command":".clear"}],"failures":[]},"errors":[]}""", 1, null)] // a clean purge
    [InlineData("""{"status":"Succeeded","output":{"sent":[],"failures":["Nodes: conflicts with materialized view"]},"errors":[]}""", 0, "Nodes: conflicts with materialized view")] // a command refused
    [InlineData("""{"status":"Failed","output":null,"errors":[{"message":"InvalidOperationException: no cluster"}]}""", 0, "shared-purge-memory failed: InvalidOperationException: no cluster")] // the function threw
    [InlineData("not json", 0, "shared-purge-memory's answer could not be read: ")] // a page that is not an envelope
    public void TheDesktopReadsWhatSharedPurgeMemoryDid(string body, int sent, string? failure)
    {
        var result = maas.Providers.SharedPurgeClient.Read(body, "shared-purge-memory");

        Assert.Equal(sent, result.Sent.Count);
        if (failure is null)
            Assert.Empty(result.Failures);
        else
            Assert.StartsWith(failure, Assert.Single(result.Failures));
    }

    // The route sits beside the other routes on the same function app, so the desktop needs no new setting.
    // shared-purge-logs and shared-purge-costs each empty their own one table and nothing else.
    [Theory]
    [InlineData("logs")] // the record of what went wrong
    [InlineData("costs")] // what each turn cost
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

    // The purge route is built beside the route it is given, so the desktop reaches the same function app it already calls.
    [Fact]
    public void SharedPurgeTranscriptsIsRoutedBesideTheOtherFunctions()
        => Assert.Equal("https://evefunc.azurewebsites.net/api/shared/functions/purge-transcripts/invoke",
            maas.Providers.SharedPurgeClient.Beside("https://evefunc.azurewebsites.net/api/prepare/functions/prepare_conversation/invoke", _ => Task.FromResult("token")).UriFor(maas.Providers.FunctionAppRoutes.PurgeTranscriptsFunction));

    // Every kind the Purge page offers has a shared function, so the desktop never empties a table itself.
    [Fact]
    public void EveryKindOnThePurgePageHasASharedFunction()
        => Assert.Equal(["purge-transcripts", "purge-graph", "purge-logs", "purge-costs"],
            maas.Purge.PurgeRecordedData.Groups.Select(maas.Providers.SharedPurgeClient.FunctionFor));

    // ---- one user's rows ---------------------------------------------------------------------------

    private static (PurgeMemory Purge, List<string> Sent, List<string> Queries) OneUserPurge(
        IReadOnlyList<maas.Purge.PurgeGroup> groups, IReadOnlyList<string> turns, IReadOnlyList<string>? orphaned = null)
    {
        var sent = new List<string>();
        var queries = new List<string>();
        var purge = new PurgeMemory(
            (command, _) => { sent.Add(command); return Task.CompletedTask; },
            groups,
            (query, _) =>
            {
                queries.Add(query);
                return Task.FromResult<IReadOnlyList<string>>(query == maas.Purge.PurgeRecordedData.OrphanedNodesQuery ? orphaned ?? [] : turns);
            });
        return (purge, sent, queries);
    }

    // Transcripts and Graph for one user read their turns, delete those turns' rows table by table with Transcripts last, then the nouns no one else said.
    [Fact]
    public async Task AUsersTranscriptsAndGraphPurgeDeletesTheirTurnsWithTranscriptsLastAndThenTheirNouns()
    {
        var (purge, sent, queries) = OneUserPurge([maas.Purge.PurgeRecordedData.Transcripts, maas.Purge.PurgeRecordedData.Graph], ["turn-1", "turn-2"], ["dog"]);

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("rich"), CancellationToken.None);

        Assert.Empty(outcome.Failures);
        Assert.Equal([maas.Purge.PurgeRecordedData.UserTurnsQuery("rich"), maas.Purge.PurgeRecordedData.OrphanedNodesQuery], queries);
        Assert.Equal(
            [
                ".delete table EventHubRecords records <| EventHubRecords | where tostring(Record.TranscriptId) in (\"turn-1\", \"turn-2\") or tostring(Record.TurnId) in (\"turn-1\", \"turn-2\")",
                ".delete table TurnConfigurations records <| TurnConfigurations | where TurnId in (\"turn-1\", \"turn-2\")",
                ".delete table Chunks records <| Chunks | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table SilverChunks records <| SilverChunks | where array_length(set_intersect(TranscriptIds, dynamic([\"turn-1\", \"turn-2\"]))) > 0",
                ".delete table Nodes records <| Nodes | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table Edges records <| Edges | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table TranscriptEntities records <| TranscriptEntities | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete table Transcripts records <| Transcripts | where TranscriptId in (\"turn-1\", \"turn-2\")",
                ".delete materialized-view NodeFirstAndLastSeen records <| NodeFirstAndLastSeen | where Id in (\"dog\")"
            ],
            sent);
    }

    // Graph alone for one user prunes the view after its rows go; Transcripts alone leaves the graph and the view as they are.
    [Theory]
    [InlineData("graph", "Nodes,Edges,TranscriptEntities,NodeFirstAndLastSeen")] // the graph and its entities; the vectors are shared by text, so they stay
    [InlineData("transcripts", "EventHubRecords,TurnConfigurations,Chunks,SilverChunks,Transcripts")] // the turns, their chunks and the Silver chunks made from them, and nothing of the graph
    public async Task AUsersGraphAndTranscriptsGoApart(string kind, string tables)
    {
        var group = kind == "graph" ? maas.Purge.PurgeRecordedData.Graph : maas.Purge.PurgeRecordedData.Transcripts;
        var (purge, sent, _) = OneUserPurge([group], ["turn-1"], ["dog"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("rich"), CancellationToken.None);

        Assert.Equal(tables.Split(','), sent.Select(command => command.Split(' ')[2]));
    }

    // Logs for one user go by turn.
    [Fact]
    public async Task AUsersLogsPurgeDeletesOnlyTheirLoggedTurns()
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], ["turn-1"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("rich"), CancellationToken.None);

        Assert.Equal(["Logs"], sent.Select(command => command.Split(' ')[2]));
        Assert.All(sent, command => Assert.EndsWith("TurnId in (\"turn-1\")", command));
    }

    // A user with no turns has nothing to lose, so nothing is sent and the view is not searched; Costs is left out because it is refused for one user.
    [Fact]
    public async Task AUserWithNoTurnsSendsNothing()
    {
        var (purge, sent, queries) = OneUserPurge(maas.Purge.PurgeRecordedData.Groups.Where(group => group.ByUser).ToArray(), []);

        var outcome = await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("nobody"), CancellationToken.None);

        Assert.Empty(sent);
        Assert.Empty(outcome.Failures);
        Assert.Single(queries);
    }

    // A command names at most TurnsPerCommand turns, so a long history is split rather than sent as one oversized command.
    [Theory]
    [InlineData(500, 1)] // exactly one command's worth
    [InlineData(501, 2)] // one turn over
    public async Task AUsersTurnsAreSplitAcrossCommands(int turns, int commands)
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], Enumerable.Range(0, turns).Select(n => $"t{n}").ToArray());

        await purge.PurgeAsync(maas.Purge.PurgeWhose.Only("rich"), CancellationToken.None);

        Assert.Equal(commands, sent.Count);
    }

    // A trial's purge finds every user its id begins, the trial's persona and each benchmark question's user, and deletes only their turns.
    [Fact]
    public async Task ATrialsPurgeDeletesOnlyTheUsersItsIdBegins()
    {
        var (purge, sent, queries) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], ["turn-1"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.UsersStartingWith("tr-1a2b"), CancellationToken.None);

        Assert.Equal("Transcripts | where iff(isempty(UserId), tostring(Payload.UserId), UserId) startswith \"tr-1a2b\" | summarize by Id = TranscriptId", Assert.Single(queries));
        Assert.All(sent, command => Assert.StartsWith(".delete table", command));
    }

    // A user id is quoted, so one with a quote in it cannot end the literal.
    [Fact]
    public void AUsersTurnsAreFoundByTheirQuotedId()
        => Assert.Equal("Transcripts | where (UserId == \"o'brien\" or (isempty(UserId) and tostring(Payload.UserId) == \"o'brien\")) | summarize by Id = TranscriptId",
            maas.Purge.PurgeRecordedData.UserTurnsQuery("o'brien"));

    // A function app built without a way to read turns says so rather than purging everyone instead.
    [Fact]
    public async Task WithoutAWayToReadTurnsAUsersPurgeSendsNothing()
    {
        var sent = new List<string>();
        var outcome = await new PurgeMemory((command, _) => { sent.Add(command); return Task.CompletedTask; }).PurgeAsync(maas.Purge.PurgeWhose.Only("rich"), CancellationToken.None);

        Assert.Empty(sent);
        Assert.Equal("the function app was built without a way to read turns, so one user's rows cannot be found", Assert.Single(outcome.Failures));
    }

    // The shared functions read whose rows from the body; a field that is not a non-empty string is not there.
    [Theory]
    [InlineData("""{"everyone":true}""", null, false)] // everyone, said on purpose
    [InlineData("""{"userId":" rich "}""", "rich", false)] // one user, trimmed
    [InlineData("""{"exceptUserId":"rich"}""", "rich", true)] // everyone but one user
    [InlineData("""{"userId":"ann","exceptUserId":"rich"}""", "rich", true)] // both: the narrower loss wins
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

    // The desktop sends everyone true for everyone, userId for one user and exceptUserId for everyone but one.
    [Theory]
    [InlineData(null, false, """{"everyone":true}""")] // everyone
    [InlineData("rich", false, """{"userId":"rich"}""")] // one user
    [InlineData("rich", true, """{"exceptUserId":"rich"}""")] // everyone but one user
    [InlineData("tr-", false, """{"userIdStartsWith":"tr-"}""", true)] // every user whose id begins with it: every trial user
    public void TheDesktopSendsWhoseRows(string? userId, bool except, string body, bool startsWith = false)
        => Assert.Equal(body, maas.Providers.SharedPurgeClient.BodyFor(new maas.Purge.PurgeWhose(userId, except, startsWith)));

    // All users but me deletes every turn's rows except mine, one command a table, keeping rows tied to no turn.
    [Fact]
    public async Task AllUsersButMeKeepsMyTurnsAndRowsTiedToNoTurn()
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Graph, maas.Purge.PurgeRecordedData.Logs], ["mine"]);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.AllBut("rich"), CancellationToken.None);

        Assert.Equal(
            [
                ".delete table Nodes records <| Nodes | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table Edges records <| Edges | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table TranscriptEntities records <| TranscriptEntities | where isnotempty(TranscriptId) and TranscriptId !in (\"mine\")",
                ".delete table Logs records <| Logs | where isnotempty(TurnId) and TurnId !in (\"mine\")"
            ],
            sent);
    }

    // All users but me, when I have no turns, still deletes every other turn's rows rather than nothing.
    [Fact]
    public async Task AllUsersButMeWithNoTurnsOfMineDeletesEveryTurn()
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Logs], []);

        await purge.PurgeAsync(maas.Purge.PurgeWhose.AllBut("rich"), CancellationToken.None);

        Assert.Equal(".delete table Logs records <| Logs | where isnotempty(TurnId)", Assert.Single(sent));
    }

    // Costs are everyone's, so a purge of them for any narrower choice is refused and sends nothing.
    [Theory]
    [InlineData(false)] // one user
    [InlineData(true)] // everyone but one user
    public async Task CostsAreNeverPurgedForFewerThanEveryone(bool except)
    {
        var (purge, sent, _) = OneUserPurge([maas.Purge.PurgeRecordedData.Costs], ["turn-1"]);

        var outcome = await purge.PurgeAsync(new maas.Purge.PurgeWhose("rich", except), CancellationToken.None);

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
            .PurgeTranscriptsAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "rich" }, CancellationToken.None);

        Assert.NotEmpty(sent);
        Assert.All(sent, command => Assert.StartsWith(".delete ", command));
    }

    // The Purge page lists each user by name with their turn count, and by id when the transcripts recorded no name.
    [Fact]
    public void ThePurgePageListsEachUserByNameOrId()
    {
        var rows = maas.Data.KustoTable.Read("""
            {"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"UserId"},{"ColumnName":"Turns"},{"ColumnName":"Name"}],
            "Rows":[["oid-1",12,"Alex"],["test-user-1",1,""],["",3,"Nobody"]]}]}
            """);

        Assert.Equal(["Alex (12 turns)", "test-user-1 (1 turn)"], maas.Purge.PurgeUser.Read(rows).Select(user => user.Label));
    }

    // A person recorded with no name, or with their id as one, takes the name Entra holds; a recorded name and an id Entra did not answer for stay.
    [Theory]
    [InlineData("11110002-0000-4000-8000-000000000002", "", "Alex Doe (adoe@contoso.onmicrosoft.com) (5 turns)")] // recorded without a name
    [InlineData("11110002-0000-4000-8000-000000000002", "11110002-0000-4000-8000-000000000002", "Alex Doe (adoe@contoso.onmicrosoft.com) (5 turns)")] // its id as its name
    [InlineData("11110002-0000-4000-8000-000000000002", "Alex", "Alex (5 turns)")] // a recorded name wins
    [InlineData("eve-run-000000000001", "", "eve-run-000000000001 (5 turns)")] // no name from Entra
    public void APersonIsListedByTheNameEntraHolds(string userId, string recorded, string label)
    {
        var names = new System.Collections.Generic.Dictionary<string, string> { ["11110002-0000-4000-8000-000000000002"] = "Alex Doe (adoe@contoso.onmicrosoft.com)" };
        Assert.Equal(label, Assert.Single(maas.Purge.PurgeUser.Named([new maas.Purge.PurgeUser(userId, recorded, 5)], names)).Label);
    }

    // A trial user is named for the test it played, not "eve": its evaluation, run, memory, pass and question, and by id once its trial is gone.
    [Theory]
    [InlineData("tr-0123456789ab-q-77", 13, "MegaSmokeTest · Run 5 · Persistent · Pass 2 · q-77 (13 turns)")] // a benchmark question's user
    [InlineData("tr-0123456789ab", 1, "MegaSmokeTest · Run 5 · Persistent · Pass 2 (1 turn)")] // a persona trial's one user
    [InlineData("tr-fedcba987654-q-1", 4, "tr-fedcba987654-q-1 (4 turns)")] // its trial's rows are gone: by id
    public void ATrialUserIsNamedForItsTest(string userId, int turns, string label)
    {
        var origins = maas.Purge.TrialUserNames.ReadOrigins(maas.Data.KustoTable.Read("""
            {"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"TrialId"},{"ColumnName":"Evaluation"},{"ColumnName":"Run"},{"ColumnName":"MemoryType"},{"ColumnName":"Pass"}],
            "Rows":[["tr-0123456789ab","MegaSmokeTest",5,"persistent",2]]}]}
            """));

        Assert.Equal(label, maas.Purge.TrialUserNames.Label(new maas.Purge.PurgeUser(userId, "eve", turns), origins));
        // Chat acting as it names it the same, without the turn count.
        Assert.Equal(label[..label.LastIndexOf(" (", StringComparison.Ordinal)], maas.Purge.TrialUserNames.Name(userId, origins));
    }

    // The Graph's choice of trial users is one per run, every memory, pass and question of it together; a trial whose rows are gone is its own group.
    [Fact]
    public void TrialUsersAreGatheredByTheRunThatMadeThem()
    {
        var origins = maas.Purge.TrialUserNames.ReadOrigins(maas.Data.KustoTable.Read("""
            {"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"TrialId"},{"ColumnName":"Evaluation"},{"ColumnName":"Run"},{"ColumnName":"MemoryType"},{"ColumnName":"Pass"}],
            "Rows":[["tr-0123456789ab","MegaSmokeTest",5,"persistent",1],["tr-111111111111","MegaSmokeTest",5,"ephemeral",1]]}]}
            """));
        maas.Purge.PurgeUser[] users =
        [
            new("tr-0123456789ab-q-1", "eve", 10), new("tr-0123456789ab-q-2", "eve", 4), new("tr-111111111111-q-1", "eve", 6), new("tr-fedcba987654-q-1", "eve", 2)
        ];

        var groups = maas.Purge.TrialUserNames.RunGroups(users, origins);

        Assert.Equal(["MegaSmokeTest · Run 5 (3 users, 20 turns)", "tr-fedcba987654 (1 user, 2 turns)"], groups.Select(group => group.Label));
        Assert.Equal(3, groups[0].UserIds.Count);
    }

    // Trial users are told from people by the prefix every trial id carries, so one choice can empty them all.
    [Theory]
    [InlineData("tr-0123456789ab-q-77", true)] // a benchmark question's user
    [InlineData("oid-1", false)] // a person
    public void ATrialUserIsKnownByItsPrefix(string userId, bool trial)
        => Assert.Equal(trial, maas.Purge.TrialUserNames.IsTrialUser(userId));

    // Backfill sends only turns never restated unless every turn is asked for, never one with no prompt, and each turn once, oldest first.
    [Fact]
    public void BackfillSendsTheChosenPeoplesUnrestatedTurnsOldestFirst()
    {
        static maas.Data.TranscriptExchange Turn(string exchange, string user, int minute, string prompt = "hello", string summary = "")
            => new(DateTimeOffset.UnixEpoch.AddMinutes(minute), "c", exchange, "t" + exchange, prompt, "", "hi", "", 0, "Test Person", "", "model") { UserId = user, TurnSummary = summary };
        var turns = new[]
        {
            Turn("b", "oid-1", 2),
            Turn("a", "oid-1", 1),
            Turn("a", "oid-1", 1),                       // the same turn read twice: sent once
            Turn("c", "oid-1", 3, summary: "Asked: x"),  // restated already
            Turn("d", "oid-1", 4, prompt: " "),          // nothing to summarize
            Turn("e", "oid-2", 5),                       // someone else's
        };

        Assert.Equal(["a", "b"], maas.Purge.SummaryBackfill.Chosen(turns, maas.Purge.PurgeWhose.Only("oid-1"), everyTurn: false).Select(turn => turn.ExchangeId));
        Assert.Equal(["a", "b", "c"], maas.Purge.SummaryBackfill.Chosen(turns, maas.Purge.PurgeWhose.Only("oid-1"), everyTurn: true).Select(turn => turn.ExchangeId));
        Assert.Equal(["e"], maas.Purge.SummaryBackfill.Chosen(turns, maas.Purge.PurgeWhose.AllBut("oid-1"), everyTurn: false).Select(turn => turn.ExchangeId));
        Assert.Equal(["a", "b", "e"], maas.Purge.SummaryBackfill.Chosen(turns, maas.Purge.PurgeWhose.Everyone, everyTurn: false).Select(turn => turn.ExchangeId));
    }

    // The confirmation says how many turns, about what they cost and about how long they take, one of each said in the singular.
    [Theory]
    [InlineData(25, "25 turns, about $0.50 and 3 minutes")] // the first batch offered
    [InlineData(1, "1 turn, about $0.02 and 1 minute")]      // one turn, never under a minute
    public void BackfillEstimatesTheTurnsAndTheirCost(int turns, string expected)
        => Assert.Equal(expected, maas.Purge.SummaryBackfill.Estimate(turns));

    // A backfill's progress counts what was sent and what has landed, and the landed count reads only summaries written since it began.
    [Fact]
    public void BackfillProgressCountsSentAndSummarized()
    {
        Assert.Equal("Sent 25 of 25 | Summarized 7 of 25: elapsed 1:12s", maas.Purge.SummaryBackfill.Progress(25, 7, 25, TimeSpan.FromSeconds(72)));
        string query = maas.Purge.SummaryBackfill.LandedQuery(["t1", "t2"], new DateTimeOffset(2026, 12, 7, 18, 0, 0, TimeSpan.FromHours(-6)));
        Assert.Contains("TranscriptId in (\"t1\", \"t2\") and Author == \"TurnSummary\" and ingestion_time() >= datetime(2026-12-08T00:00:00Z)", query, StringComparison.Ordinal);
    }

    // The status line follows the status standard: a count as n of m, a failure only when there is one, then the time taken.
    [Theory]
    [InlineData(0, "Backfilling 23 of 312: elapsed 1:41s")]   // nothing failed: no failure part
    [InlineData(1, "Backfilling 23 of 312: 1 failed, elapsed 1:41s")] // a failure named before the time
    public void BackfillStatusReadsAsEveryStatusDoes(int failed, string expected)
        => Assert.Equal(expected, maas.Purge.SummaryBackfill.Status(23, 312, failed, TimeSpan.FromSeconds(101)));

    // A turn summarized again is read from its last summarizing alone, since every rewrite carries the turn's own time as Created.
    [Fact]
    public void ChunksAreReadFromEachTurnsLastSummarizing()
    {
        string rows = maas.Data.Chunks.LatestWrite("Mine");
        Assert.Equal("Mine | join kind=inner (Mine | summarize LastWritten = max(Written) by TranscriptId) on TranscriptId | where isnull(LastWritten) or Written >= LastWritten - 10m", rows);
    }
}
