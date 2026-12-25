using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using System.Threading;
using System;
using Xunit;
using maas.Functions;
using maas.Data;

namespace maas.Tests;

// Guards which Kusto responses are tried again; both directions fail quietly, as an empty result that reads as an empty corpus.
// See platform-kusto-clients-clone-rows-and-retry-only-transient-statuses.
public sealed class KustoRetryTests
{
    // ---- what is retried ---------------------------------------------------------------------------

    // A status Data Explorer gives while busy is retried, so a moment of load does not fail a read.
    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]        // 408 - transient by definition
    [InlineData(HttpStatusCode.TooManyRequests)]       // 429 - throttled, try later
    [InlineData(HttpStatusCode.InternalServerError)]   // 500 - Kusto's service-side failure
    [InlineData(HttpStatusCode.BadGateway)]            // 502 - a gateway in front of the cluster failed
    [InlineData(HttpStatusCode.ServiceUnavailable)]    // 503 - the cluster is unavailable
    [InlineData(HttpStatusCode.GatewayTimeout)]        // 504 - a gateway timed out
    public void ATransientStatusIsRetried(HttpStatusCode status)
        => Assert.True(KustoRetry.IsTransient(status), $"{(int)status} should be retried.");

    // ---- what is not ------------------------------------------------------------------------------

    // A status that will not change on a retry is not retried, so a wrong query fails at once with its reason.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]            // 400 - a client error: the query was wrong and stays wrong
    [InlineData(HttpStatusCode.OK)]                    // 200 - a success: nothing to retry
    public void APermanentStatusIsNotRetried(HttpStatusCode status)
        => Assert.False(KustoRetry.IsTransient(status), $"{(int)status} should not be retried.");

    // A blanket >= 500 swept in statuses no retry will change, and 505 is reachable because every caller pins HTTP/1.1.
    [Theory]
    [InlineData(HttpStatusCode.HttpVersionNotSupported)]   // 505 - an unlisted 5xx, reachable because callers pin HTTP/1.1
    public void APermanentServerStatusIsNotSweptUpByBeingFiveHundredish(HttpStatusCode status)
        => Assert.False(
            KustoRetry.IsTransient(status),
            $"{(int)status} is permanent. Retrying it only delays the real error.");

    // ---- 429 IS ACTUALLY RETRIED, not merely classified as retryable --------------------------------

    // A predicate calling 429 transient does not prove anything retries it, so this drives the loop with a real 429 sequence.
    private sealed class SequenceHandler(params HttpStatusCode[] statuses) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var status = statuses[Math.Min(Calls, statuses.Length - 1)];
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    // No real waiting: the injected delay is what makes this a millisecond test rather than a seven
    // second one, and it records what the policy asked for so the backoff can be asserted too.
    private static async Task<(HttpResponseMessage Response, int Calls, List<TimeSpan> Waits)> SendThrough(
        KustoRetryPolicy policy,
        params HttpStatusCode[] statuses)
    {
        var handler = new SequenceHandler(statuses);
        using var client = new HttpClient(handler);
        var waits = new List<TimeSpan>();

        var response = await KustoRetry.SendAsync(
            token => client.GetAsync("https://example.invalid/v2/rest/query", token),
            policy,
            delay: (wait, _) => { waits.Add(wait); return Task.CompletedTask; });

        return (response, handler.Calls, waits);
    }

    // A throttled read waits and asks again, so a 429 is a delay and not a failure.
    [Fact]
    public async Task AThrottledReadIsTriedAgainRatherThanFailingOnTheFirstFourTwentyNine()
    {
        var (response, calls, waits) = await SendThrough(
            KustoRetryPolicy.Runtime,
            HttpStatusCode.TooManyRequests,
            HttpStatusCode.TooManyRequests,
            HttpStatusCode.OK);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, calls);
        Assert.Equal(2, waits.Count);

        Assert.All(waits, wait => Assert.True(
            wait > TimeSpan.Zero,
            "A retry that does not wait is a burst, which is what the cluster was asking us to stop."));
    }

    // The budget must outlast a short ingestion throttle, yet stay short enough that a person does not think the app hung.
    [Fact]
    public async Task TheRuntimeBudgetIsLongEnoughToOutlastAShortThrottle()
    {
        var (_, _, waits) = await SendThrough(
            KustoRetryPolicy.Runtime,
            HttpStatusCode.TooManyRequests);

        var total = waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait);

        Assert.True(
            total >= TimeSpan.FromSeconds(4),
            $"The runtime retry budget is {total.TotalSeconds:0.0}s, which expires before a short throttle clears.");

        Assert.True(
            total <= TimeSpan.FromSeconds(12),
            $"The runtime retry budget is {total.TotalSeconds:0.0}s. A person watching a tab decides the app " +
            "has hung well before this; the deploy profile is the one allowed to wait minutes.");
    }

    // When the attempts run out the failure must still surface, because an empty result would read as an empty corpus.
    [Fact]
    public async Task WhenTheRetriesRunOutTheFailureIsStillVisible()
    {
        var (response, calls, _) = await SendThrough(
            KustoRetryPolicy.Runtime,
            HttpStatusCode.TooManyRequests);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal(KustoRetryPolicy.Runtime.MaxAttempts, calls);
    }

    // A bad request is sent once, so a broken query is not repeated against the cluster.
    [Fact]
    public async Task APermanentFailureIsNotRetried()
    {
        var (response, calls, _) = await SendThrough(
            KustoRetryPolicy.Runtime,
            HttpStatusCode.BadRequest);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1, calls);
    }

    // ---- a function app write that Data Explorer throttled ------------------------------------------

    private static async Task<(KustoReply Reply, int Sends, List<TimeSpan> Waits)> SendCommandThrough(params int[] statuses)
    {
        var answers = new Queue<int>(statuses);
        int sends = 0;
        var waits = new List<TimeSpan>();

        var reply = await KustoThrottle.SendAsync(
            _ => { sends++; return Task.FromResult(new KustoReply(answers.Dequeue(), null, string.Empty)); },
            CancellationToken.None,
            (wait, _) => { waits.Add(wait); return Task.CompletedTask; });

        return (reply, sends, waits);
    }

    // A command is sent again only when throttled and always after a wait, since another burst is what the cluster refused.
    [Theory]
    [InlineData(new[] { 200 }, 200, 1)]                     // answered first time: one send, no wait
    [InlineData(new[] { 429, 429, 200 }, 200, 3)]           // throttled twice, then written: the arm goes on
    [InlineData(new[] { 400 }, 400, 1)]                     // a refused command is not sent again
    [InlineData(new[] { 504 }, 504, 1)]                     // a gateway timeout may have run, so it is not sent again
    [InlineData(new[] { 429, 429, 429, 429, 429, 429 }, 429, 6)] // still throttled after every wait: the last 429 comes back
    public async Task AThrottledCommandIsSentAgainAndNothingElseIs(int[] statuses, int finalStatus, int expectedSends)
    {
        var (reply, sends, waits) = await SendCommandThrough(statuses);

        Assert.Equal(finalStatus, reply.Status);
        Assert.Equal(expectedSends, sends);
        Assert.Equal(expectedSends - 1, waits.Count);
        Assert.All(waits, wait => Assert.True(wait > TimeSpan.Zero, "A send again without a wait is the burst the cluster refused."));
    }

    // Three arms write at once on a capacity of one, so the waits must outlast the other two arms' appends.
    [Fact]
    public async Task TheThrottleWaitsOutlastTheOtherArmsWrites()
    {
        var (_, _, waits) = await SendCommandThrough(429, 429, 429, 429, 429, 429);
        var total = waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait);

        Assert.True(total >= TimeSpan.FromSeconds(30), $"The waits add to {total.TotalSeconds:0}s, shorter than a throttled append has taken to clear.");
        Assert.True(total <= TimeSpan.FromSeconds(90), $"The waits add to {total.TotalSeconds:0}s, long enough to look like a stuck run.");
    }

    // ---- the function app's store reads, on its own client ------------------------------------------

    // The function app's client answers a KustoReply, not an HttpResponseMessage, so its reads must still be retried by the one rule.
    [Theory]
    [InlineData(new[] { 503, 200 }, 200, 2)]   // the cluster was busy, then answered: the read goes on
    [InlineData(new[] { 400 }, 400, 1)]        // a refused query is not sent again
    public async Task AFunctionAppReadIsRetriedByTheSameRuleAsTheDesktops(int[] statuses, int finalStatus, int expectedSends)
    {
        var answers = new Queue<int>(statuses);
        int sends = 0;
        int discarded = 0;

        var reply = await KustoRetry.SendAsync(
            _ => { sends++; return Task.FromResult(new KustoReply(answers.Dequeue(), null, string.Empty)); },
            static answer => (HttpStatusCode)answer.Status,
            KustoRetryPolicy.Runtime,
            discard: _ => discarded++,
            delay: (_, _) => Task.CompletedTask);

        Assert.Equal(finalStatus, reply.Status);
        Assert.Equal(expectedSends, sends);
        Assert.Equal(expectedSends - 1, discarded);
    }

    // A store reads through the query it is given, so the function app's stores reach no client but its own, and a refusal still names its status.
    [Fact]
    public async Task AStoreReadsThroughTheQueryItIsGiven()
    {
        string? sent = null;
        var store = new TranscriptStore("Transcripts", (csl, _) =>
        {
            sent = csl;
            return Task.FromResult(new KustoAnswer(400, "BadRequest", "{\"error\":\"refused\"}"));
        });

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(
            () => store.RecallTurnsAsync(["dog"], "conversation-a", "person-a"));

        Assert.StartsWith("Transcripts", sent);
        Assert.Contains("400", refused.Message);
    }
}

// Rows read from a Kusto response must outlive the document they were parsed from: platform-json-elements-do-not-outlive-their-document.
// KustoTable is the one reader every store goes through, so the rule is held there.
public sealed class KustoTableLifetimeTests
{
    // A v2 response in the shape Kusto returns, with the frames it wraps the result in.
    // Two rows, because one row is enough to throw and two prove the whole list survives.
    private const string CostResponse = """
        [
          { "FrameType": "DataSetHeader", "IsProgressive": false, "Version": "v2.0" },
          {
            "FrameType": "DataTable",
            "TableId": 0,
            "TableKind": "QueryProperties",
            "TableName": "@ExtendedProperties",
            "Columns": [ { "ColumnName": "Value", "ColumnType": "dynamic" } ],
            "Rows": [ [ "{\"Visualization\":null}" ] ]
          },
          {
            "FrameType": "DataTable",
            "TableId": 1,
            "TableKind": "PrimaryResult",
            "TableName": "PrimaryResult",
            "Columns": [
              { "ColumnName": "Timestamp", "ColumnType": "datetime" },
              { "ColumnName": "Caller", "ColumnType": "string" },
              { "ColumnName": "Channel", "ColumnType": "string" },
              { "ColumnName": "Model", "ColumnType": "string" },
              { "ColumnName": "InputTokens", "ColumnType": "long" },
              { "ColumnName": "OutputTokens", "ColumnType": "long" },
              { "ColumnName": "Measured", "ColumnType": "bool" },
              { "ColumnName": "InputPerMillion", "ColumnType": "real" }
            ],
            "Rows": [
              [ "2026-09-26T21:25:27.0000000Z", "enrich", "windows", "claude-haiku-4-5", 213, 140, true, 3.75 ],
              [ "2026-09-26T21:29:00.0000000Z", "enrich", "automated", "claude-haiku-4-5", 479, 148, true, 3.75 ]
            ]
          },
          { "FrameType": "DataSetCompletion", "HasErrors": false, "Cancelled": false }
        ]
        """;

    // ---- rows outlive the document ----------------------------------------------------------------

    // A field is read after KustoTable.Read returns, because counting rows alone passes on rows that still point into a disposed document.
    [Fact]
    public void RowsCanBeReadAfterTheDocumentTheyCameFromIsGone()
    {
        var rows = KustoTable.Read(CostResponse);

        // The parse is over. Anything the rows point at must be theirs.
        Assert.Equal(2, rows.Count);

        Assert.Equal("enrich", rows[0].Text("Caller"));
        Assert.Equal("windows", rows[0].Text("Channel"));
        Assert.Equal("automated", rows[1].Text("Channel"));
    }

    // EVERY ACCESSOR, not just Text. They all route through Text, but a future one might not, and
    // the exception is thrown by the element rather than by the accessor.
    [Fact]
    public void EveryAccessorWorksOnADetachedRow()
    {
        var row = KustoTable.Read(CostResponse)[0];

        Assert.Equal(new DateTimeOffset(2026, 9, 26, 21, 25, 27, TimeSpan.Zero), row.Time("Timestamp"));
        Assert.Equal(213, row.Int("InputTokens"));
        Assert.Equal(140, row.Int("OutputTokens"));
        Assert.True(row.Bool("Measured"));
        Assert.Equal(3.75m, row.Money("InputPerMillion"));
    }

    // A second parse is the likeliest buffer-reuse case, so detached rows must survive it.
    // If they still pointed into pooled memory, these reads would drift or throw.
    [Fact]
    public void RowsSurviveAnotherDocumentBeingParsedAfterwards()
    {
        var rows = KustoTable.Read(CostResponse);

        using (var noise = JsonDocument.Parse(
            """[{"FrameType":"DataTable","TableKind":"PrimaryResult","Columns":[{"ColumnName":"Caller"}],"Rows":[["something else entirely"]]}]"""))
        {
            _ = noise.RootElement.GetArrayLength();
        }

        Assert.Equal("enrich", rows[0].Text("Caller"));
        Assert.Equal("automated", rows[1].Text("Channel"));
    }

    // ---- what the reader picks out ------------------------------------------------------------------

    // THE PRIMARY RESULT, NOT THE FIRST TABLE. Kusto puts QueryProperties ahead of it, and a reader
    // that took the first DataTable would render the visualization blob as the ledger.
    [Fact]
    public void ThePrimaryResultIsPickedOutOfTheFrames()
    {
        var rows = KustoTable.Read(CostResponse);

        Assert.Equal(2, rows.Count);
        Assert.Null(rows[0].Text("Value"));
    }

    // BY NAME, NOT BY POSITION. The projection fixes the order today; a column inserted rather than
    // appended would silently shift every value one to the left in a positional reader.
    [Fact]
    public void ColumnsAreReadByNameSoInsertingOneDoesNotShiftTheRest()
    {
        string shifted = CostResponse
            .Replace("""{ "ColumnName": "Caller", "ColumnType": "string" },""", """{ "ColumnName": "Inserted", "ColumnType": "string" }, { "ColumnName": "Caller", "ColumnType": "string" },""")
            .Replace(""""enrich", "windows"""", """"NEW", "enrich", "windows"""")
            .Replace(""""enrich", "automated"""", """"NEW", "enrich", "automated"""");

        var rows = KustoTable.Read(shifted);

        Assert.Equal("enrich", rows[0].Text("Caller"));
        Assert.Equal("windows", rows[0].Text("Channel"));
    }

    // An empty result is not an error: a query that matched nothing is an ordinary state, not a failure.
    [Fact]
    public void AQueryThatMatchedNothingReadsAsNoRows()
    {
        string empty = """
            [
              { "FrameType": "DataTable", "TableKind": "PrimaryResult",
                "Columns": [ { "ColumnName": "Caller", "ColumnType": "string" } ],
                "Rows": [] }
            ]
            """;

        Assert.Empty(KustoTable.Read(empty));
    }

    // A response with no result table reads as no rows, rather than throwing on a command that returns nothing.
    [Theory]
    [InlineData("")] // no response text at all
    [InlineData("""[{"FrameType":"DataSetCompletion","HasErrors":false}]""")] // v2 frames with no PrimaryResult table
    [InlineData("""{"Tables":[]}""")] // the object-wrapped shape with no tables in it
    public void AResponseWithNoResultTableReadsAsNoRows(string responseText)
        => Assert.Empty(KustoTable.Read(responseText));

    // A query the cluster gave up on answers 200 with the rows it had, often none, so its last frame's word is what tells that from nothing found.
    [Theory]
    [InlineData("""[{"FrameType":"DataSetCompletion","HasErrors":true,"OneApiErrors":[{"error":{"message":"low memory"}}]}]""", "low memory")] // given up on
    [InlineData("""[{"FrameType":"DataSetCompletion","HasErrors":true,"OneApiErrors":[{"error":{"message":"Request is invalid and cannot be executed.","@message":"Runaway query (E_RUNAWAY_QUERY).\nJoin output block has exceeded the memory budget."}}]}]""", "Runaway query (E_RUNAWAY_QUERY). Join output block has exceeded the memory budget")] // its own reason, not the message that gives none
    [InlineData("""[{"FrameType":"DataSetCompletion","HasErrors":true,"OneApiErrors":["stopped"]}]""", """["stopped"]""")] // a shape not known: whole
    [InlineData("""[{"FrameType":"DataSetCompletion","HasErrors":true}]""", "no reason given")] // given up on, no reason sent
    [InlineData("""[{"FrameType":"DataSetCompletion","HasErrors":false}]""", null)] // finished
    [InlineData("", null)] // no text
    [InlineData("""{"Tables":[{"TableName":"Table_0","Columns":[],"Rows":[{"Exceptions":["low memory"]}]}]}""", """["low memory"]""")] // v1, given up on with no rows
    [InlineData("""{"Tables":[{"TableName":"Table_0","Columns":[],"Rows":[["a"],{"Exceptions":["low memory"]}]}]}""", """["low memory"]""")] // v1, given up on after some rows
    [InlineData("""{"Tables":[{"TableName":"Table_0","Columns":[],"Rows":[["Exceptions"],[{"Exceptions":["said in a cell"]}]]}]}""", null)] // v1, finished, the word only in its cells
    [InlineData("""{"Tables":[]}""", null)] // v1, finished with no table
    public void AQueryTheClusterGaveUpOnSaysWhy(string responseText, string? expected)
        => Assert.Equal(expected, KustoTable.Unfinished(responseText));

    // Every function app read goes through Finished, so a reply the cluster gave up on fails with its words and one refused outright is left to its caller.
    [Theory]
    [InlineData(200, """[{"FrameType":"DataSetCompletion","HasErrors":true,"OneApiErrors":[{"error":{"message":"low memory"}}]}]""", "low memory")] // given up on
    [InlineData(200, """[{"FrameType":"DataSetCompletion","HasErrors":false}]""", null)] // finished
    [InlineData(200, """{"Tables":[{"Rows":[{"Exceptions":["low memory"]}]}]}""", "low memory")] // given up on, as v1 says it
    [InlineData(400, """[{"FrameType":"DataSetCompletion","HasErrors":true}]""", null)] // refused outright, which its caller reports
    public void AReplyTheClusterGaveUpOnFailsWithItsWords(int status, string responseText, string? said)
    {
        var reply = new KustoReply(status, null, responseText);
        if (said is null)
        {
            Assert.Same(reply, reply.Finished());
            return;
        }
        var error = Assert.Throws<InvalidOperationException>(() => reply.Finished());
        Assert.Contains(said, error.Message);
    }

    // The function app reads the same rows as JSON objects, every column in the result's order with its value as it arrived.
    [Fact]
    public void TheFunctionAppReadsTheSameRowsAsJsonObjects()
    {
        var rows = KustoTable.ReadObjects(CostResponse);

        Assert.Equal(2, rows.Count);
        Assert.Equal(
            """{"Timestamp":"2026-09-26T21:25:27.0000000Z","Caller":"enrich","Channel":"windows","Model":"claude-haiku-4-5","InputTokens":213,"OutputTokens":140,"Measured":true,"InputPerMillion":3.75}""",
            rows[0].ToJsonString());
    }

    // The function app reads v1, whose tables carry no TableKind, so the first table shaped like a result is the one read.
    [Fact]
    public void AV1AnswerIsReadFromItsFirstTable()
    {
        var rows = KustoTable.ReadObjects("""
            {"Tables":[{"TableName":"Table_0","Columns":[{"ColumnName":"Id","DataType":"String"}],"Rows":[["seed-1"]]},
                       {"TableName":"Table_1","Columns":[{"ColumnName":"Value","DataType":"String"}],"Rows":[["status"]]}]}
            """);

        Assert.Equal("""{"Id":"seed-1"}""", Assert.Single(rows).ToJsonString());
    }

    // A MISSING COLUMN IS NULL, NOT AN EXCEPTION. Rows written before a column existed are read by
    // the same code as rows written after it.
    [Fact]
    public void AColumnTheRowDoesNotHaveReadsAsNull()
    {
        var row = KustoTable.Read(CostResponse)[0];

        Assert.Null(row.Text("TurnId"));
        Assert.Null(row.Bool("NoSuchFlag"));
        Assert.Equal(0, row.Int("NoSuchCount"));
    }
}

// Guards the escaping every read path builds its `| where` predicates from: decision-data-explorer-names-and-escaping-are-declared-once.
public sealed class KustoTextTests
{
    // ---- the one literal ---------------------------------------------------------------------------

    // An apostrophe is kept inside one double-quoted literal; a doubled single quote, the old rule, read "I'm" as two literals joined, "Im".
    [Theory]
    [InlineData("I'm going", "\"I'm going\"")] // an apostrophe, the case that dropped it
    [InlineData("Rigby's grave", "\"Rigby's grave\"")] // a possessive
    [InlineData("''", "\"''\"")] // quotes that the old rule doubled again
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")] // a double quote, escaped so it cannot end the literal
    [InlineData("", "\"\"")] // empty
    public void AnApostropheIsKeptInsideOneLiteral(string input, string expected)
        => Assert.Equal(expected, KustoText.Quote(input));

    // A row belongs to a user by its UserId column, and by Payload.UserId only when that column is empty, as a row written before it was.
    [Theory]
    [InlineData("'ash'", "(UserId == 'ash' or (isempty(UserId) and tostring(Payload.UserId) == 'ash'))")] // one user
    [InlineData("'ash', 'tr-1'", "(UserId in ('ash', 'tr-1') or (isempty(UserId) and tostring(Payload.UserId) in ('ash', 'tr-1')))")] // several users
    public void ATranscriptsRowIsAUsersByItsColumnFirst(string literals, string expected)
        => Assert.Equal(expected, literals.Contains(',') ? maas.Data.TranscriptUser.IsAnyOf(literals) : maas.Data.TranscriptUser.Is(literals));

    // A typed literal carries its value in invariant form and a missing value as a typed null, never as 0, since an unpriced cost is not free.
    [Fact]
    public void ATypedLiteralWritesAMissingValueAsATypedNull()
    {
        Assert.Equal("int(7)", KustoText.Int(7));
        Assert.Equal("datetime(2026-11-18T21:03:00.0000000Z)", KustoText.Time(new DateTimeOffset(2026, 11, 18, 15, 3, 0, TimeSpan.FromHours(-6))));
        Assert.Equal("datetime(null)", KustoText.Time(null));
        Assert.Equal("real(0.25)", KustoText.Real(0.25m));
        Assert.Equal("real(null)", KustoText.Real(null));
    }

}

// The read-only checks run after Data Explorer refuses a command with 400, so the log carries a reason the bare response lacks.
public sealed class KustoCommandDiagnosisTests
{
    private const string Append = ".set-or-append Trials <|\ndatatable(TrialId: string)\n[\n    \"tr-1\"\n]\n| project TrialId";

    // The table a refused command wrote to is read from its own text, so the diagnosis checks the right table.
    [Theory]
    [InlineData(Append, "Trials")] // the queue's write: set-or-append into Trials
    [InlineData(".append async Heuristics with (tags='[\"a\"]') <| datatable(X: int) [1]", "Heuristics")] // async, with properties before the arrow
    [InlineData(".create-merge table Trials (TrialId: string)", null)] // not an ingest from query: no table to check
    public void TheTableIsReadOnlyFromAnIngestFromQuery(string command, string? table)
        => Assert.Equal(table, KustoCommandDiagnosis.TableOf(command));

    // A refused write's rows are checked as a query that stores nothing, so diagnosing a failure never writes a row.
    [Fact]
    public void TheRowsAreCheckedAloneAsAQueryThatWritesNothing()
    {
        var checks = KustoCommandDiagnosis.Checks(Append, "eve;id-1", "evedb");

        var rows = Assert.Single(checks, check => check.Kind == KustoCommandCheckKind.Query && check.Text.StartsWith("datatable", StringComparison.Ordinal));
        Assert.Equal("datatable(TrialId: string)\n[\n    \"tr-1\"\n]\n| project TrialId\n| count", rows.Text);
        Assert.All(checks, check => Assert.False(check.Text.TrimStart().StartsWith(".set", StringComparison.Ordinal) || check.Text.TrimStart().StartsWith(".append", StringComparison.Ordinal)));
    }

    // The refusal is found by the request id the command was sent under, so the reason read is that command's.
    [Fact]
    public void TheRefusalIsLookedUpByTheRequestIdTheCommandWasSentUnder()
    {
        var first = KustoCommandDiagnosis.Checks(Append, "eve;id-1", "evedb")[0];

        Assert.Equal(KustoCommandCheckKind.Management, first.Kind);
        Assert.Contains("ClientActivityId == \"eve;id-1\"", first.Text, StringComparison.Ordinal);
    }

    // A command that writes no table still gets the refusal and role checks, so every refused command is diagnosed.
    [Fact]
    public void AnyOtherCommandStillGetsTheRefusalAndRoleChecksButNoTableChecks()
    {
        var checks = KustoCommandDiagnosis.Checks(".drop table Scratch", "eve;id-2", "evedb");

        Assert.Equal(3, checks.Count);
        Assert.All(checks, check => Assert.Equal(KustoCommandCheckKind.Management, check.Kind));
        Assert.Contains(".show database evedb principal roles", checks.Select(check => check.Text));
    }

    // A long check result is cut and says how much was left out, so a log line stays readable and nothing is hidden silently.
    [Fact]
    public void ALongResultIsCutAndSaysHowMuchWasLeftOut()
    {
        string line = KustoCommandDiagnosis.Line(1, 6, "write to Trials eve;id-1",
            new KustoCommandCheck("Trials's columns", KustoCommandCheckKind.Query, "Trials | getschema"),
            new string('x', KustoCommandDiagnosis.ResultCharacters + 10), failure: null);

        Assert.StartsWith("Diagnose write to Trials eve;id-1 1/6: Trials's columns. returned ", line, StringComparison.Ordinal);
        Assert.Contains("(10 more characters)", line, StringComparison.Ordinal);
        Assert.EndsWith("csl=Trials | getschema", line, StringComparison.Ordinal);
    }

    // A queued trial's write in miniature: a JSON string with commas, brackets and escaped quotes, a null time and an int.
    private const string TrialWrite = ".set-or-append Trials <|\ndatatable(TrialId: string, Snapshot: string, EndedAt: datetime, RunNumber: int)\n[\n    \"tr-1\", \"{\\\"ids\\\":[\\\"a\\\",\\\"b\\\"],\\\"n\\\":1}\", datetime(null), int(1)\n]\n| project TrialId, Evaluation = parse_json(Snapshot), EndedAt, RunNumber";

    // A datatable row splits only on its own commas, so a comma inside a value does not shift the columns.
    [Theory]
    [InlineData("\"a, b\", int(1)", 2)] // a comma inside a string does not split it
    [InlineData("\"{\\\"x\\\":[1,2]}\", datetime(null)", 2)] // brackets and escaped quotes inside a string stay whole
    [InlineData("dynamic({\"a\":1, \"b\":2}), int(3)", 2)] // a comma inside parentheses does not split
    public void ADatatableRowSplitsOnlyOnItsOwnCommas(string row, int count)
        => Assert.Equal(count, KustoCommandDiagnosis.SplitTopLevel(row).Count);

    // Each probe stores nothing and blanks one value, so the value a refusal hangs on can be found without writing.
    [Fact]
    public void EveryProbeStoresNoRowAndHoldsOneValueAtATime()
    {
        var probes = KustoCommandDiagnosis.ZeroRowProbes(TrialWrite);

        Assert.Equal(["the whole write, storing no row", "TrialId held at \"\"", "Snapshot held at \"\"", "EndedAt held at datetime(2000-01-01)", "RunNumber held at int(0)"], probes.Select(probe => probe.Name));
        Assert.All(probes, probe => Assert.EndsWith("RunNumber\n| take 0", probe.Command, StringComparison.Ordinal));
        Assert.Contains("\"tr-1\", \"\", datetime(null), int(1)", probes[2].Command, StringComparison.Ordinal);
    }

    // A command that is not a datatable write has no probes, since there is no value to hold.
    [Fact]
    public void ACommandThatIsNotADatatableWriteHasNoProbes()
        => Assert.Empty(KustoCommandDiagnosis.ZeroRowProbes(".create-merge table Trials (TrialId: string)"));

    // The probe summary names the value the refusal hangs on, so a failed write says which column was wrong.
    [Theory]
    [InlineData(true, false, "The whole write is accepted")] // refused only when a row is stored
    [InlineData(false, false, "in the command's shape")] // no single held value helps
    [InlineData(false, true, "The refusal stops only when Snapshot held at")] // one held value cures it
    public void TheProbesNameWhatTheRefusalHangsOn(bool wholeAccepted, bool snapshotAccepted, string says)
    {
        var probes = KustoCommandDiagnosis.ZeroRowProbes(TrialWrite);
        var results = probes.Select((probe, index) => (probe, index == 0 ? wholeAccepted : probe.Name.StartsWith("Snapshot", StringComparison.Ordinal) && snapshotAccepted)).ToArray();

        Assert.Contains(says, KustoCommandDiagnosis.ProbeSummary(results), StringComparison.Ordinal);
    }
}

// The copy that fills a new instance from the one it replaces: what it asks of the receiving cluster decides whether rows land in the right columns,
// whether a second run doubles a table, and whether a copied source table routes its rows twice.
public sealed class DataExplorerCopyTests
{
    private static readonly maas.Deploy.DataExplorerCopy.Column[] Target = [new("Id", "string"), new("At", "datetime"), new("Count", "long")];

    // The receiver's columns decide the copy's shape, so a source column it lacks is dropped and one it holds but the source lacks is null.
    [Fact]
    public void TheReceivingSchemaDecidesTheColumnsAndTheirOrder()
    {
        // The source holds a column the receiver lacks, lacks one the receiver has, and holds one under another type.
        var source = new maas.Deploy.DataExplorerCopy.Column[] { new("Count", "int"), new("Id", "string"), new("Retired", "string") };

        Assert.Equal("['Id'] = ['Id'], ['At'] = datetime(null), ['Count'] = tolong(['Count'])", maas.Deploy.DataExplorerCopy.Projection(Target, source));
    }

    // A copy run twice would double a table, so each is tagged and refused the second time.
    [Fact]
    public void ASecondRunOfTheSameCopyAddsNothing()
    {
        string tag = maas.Deploy.DataExplorerCopy.Tag("maas");
        string command = maas.Deploy.DataExplorerCopy.AppendCommand("Logs", tag, "source");

        Assert.Contains("tags='[\"ingest-by:copied-from-maas\"]'", command, StringComparison.Ordinal);
        Assert.Contains("ingestIfNotExists='[\"copied-from-maas\"]'", command, StringComparison.Ordinal);
    }

    // A table rewritten to drop duplicates keeps the copy's tag, or the next run copies it again.
    [Fact]
    public void ADeduplicatedTableStillReadsAsCopied()
    {
        // Rewritten without the tag, the next run would find no copied extent and append the source a second time.
        string command = maas.Deploy.DataExplorerCopy.DeduplicateCommand("Heuristics", maas.Deploy.DataExplorerCopy.Tag("maas"));

        Assert.StartsWith(".set-or-replace ['Heuristics'] with (tags='[\"ingest-by:copied-from-maas\"]')", command, StringComparison.Ordinal);
    }

    // A table the copy said it took is checked against the source's count, so a short copy is not reported as done.
    [Theory]
    [InlineData("Copied", false, 0, 100, 100, "Copied")]          // a whole copy that took every row
    [InlineData("Copied", false, 0, 90, 100, "Short")]            // a whole copy that came up short
    [InlineData("Already copied", false, 100, 100, 100, "Already copied")] // a rerun over a whole copy
    [InlineData("Copied", true, 50, 60, 10, "Copied")]            // a cutover that added every later row
    [InlineData("Copied", true, 50, 55, 10, "Short")]             // a cutover that added too few
    [InlineData("Failed", false, -1, -1, 0, "Failed")]            // a failure stays a failure
    public void EveryTableIsCheckedAgainstWhatTheSourceGaveIt(string state, bool cutover, long before, long after, long source, string expected)
        => Assert.Equal(expected, maas.Deploy.DataExplorerCopy.Verified(new("T", state, before, after, source), cutover).State);

    // Only throttling is worth waiting out; any other refusal is reported at once.
    [Theory]
    [InlineData("AssistantNames: the copy ended Throttled: The control command was aborted", true)] // the operation's own state
    [InlineData("Request is throttled", true)]                                                     // the service's refusal
    [InlineData("403 Forbidden", false)]                                                           // a refusal that waiting does not cure
    public void OnlyAThrottledTableIsTriedAgain(string message, bool throttled)
        => Assert.Equal(throttled, maas.Deploy.DataExplorerCopy.IsThrottled(new InvalidOperationException(message)));

    // A cutover copies only the rows taken in after the first copy, under a tag of its own, so it neither repeats nor is refused.
    [Fact]
    public void ACutoverCopyTakesOnlyLaterRowsUnderATagOfItsOwn()
    {
        // Under the first copy's tag a cutover's rows would be refused as already copied; without the filter every row would come again.
        var since = new DateTime(2026, 12, 14, 4, 50, 0, DateTimeKind.Utc);

        Assert.Equal("copied-from-maas-since-202612140450", maas.Deploy.DataExplorerCopy.Tag("maas", since));
        Assert.Equal("source | where ingestion_time() > datetime(2026-12-14T04:50:00Z)", maas.Deploy.DataExplorerCopy.Rows("source", since));
        Assert.Equal("source", maas.Deploy.DataExplorerCopy.Rows("source", null));
    }

    // The receiver's update policies are turned off during a copy, or a copied source table would route its rows a second time.
    [Theory]
    [InlineData(null, null)]                                                         // a table with no policy is left alone
    [InlineData("[]", null)]                                                         // an empty policy array is left alone
    [InlineData("[{\"Source\":\"A\",\"IsEnabled\":false}]", null)]                  // a policy already off needs no change
    [InlineData("[{\"Source\":\"A\",\"IsEnabled\":true}]", "[{\"Source\":\"A\",\"IsEnabled\":false}]")] // a policy on is turned off, the rest kept
    public void OnlyAPolicyThatIsOnIsTurnedOff(string? policy, string? expected)
        => Assert.Equal(expected, maas.Deploy.DataExplorerCopy.Disabled(policy));

    // The copy ends with every policy on, whatever it found, so one stopped part-way is repaired by the next.
    [Theory]
    [InlineData(null, null)]                                                         // a table with no policy is left alone
    [InlineData("[{\"Source\":\"A\",\"IsEnabled\":true}]", null)]                  // a policy already on needs no change
    [InlineData("[{\"Source\":\"A\",\"IsEnabled\":false}]", "[{\"Source\":\"A\",\"IsEnabled\":true}]")] // a policy left off is turned on
    public void EveryPolicyLeftOffIsTurnedOn(string? policy, string? expected)
        => Assert.Equal(expected, maas.Deploy.DataExplorerCopy.Enabled(policy));
}

// validate_query judges a query from its text and from Data Explorer's plan of it. A rule missed lets a slow query through; one seen where there is none
// has a good query rewritten for nothing, so both sides are here.
public sealed class QueryRulesTests
{
    [Theory]
    [InlineData("let held = toscalar(Chunks | summarize make_set(Id)); Turns | where Id in (held) | take 5", "K1 Breaks 1", "a whole list looked in for every row")]
    [InlineData("let Refined = toscalar(CurrentSilver | mv-expand BronzeKey = BronzeKeys to typeof(string) | summarize make_set(BronzeKey)); Bronze | extend Unrefined = not(set_has_element(Refined, Key)) | take 5", "K1 Breaks 1", "the line that stopped the search of memory on December 24")]
    [InlineData("let held = toscalar(Chunks | top 9 by At | summarize make_set(Id)); Turns | where Id in (held) | take 5", "", "a list kept short")]
    [InlineData("let newest = toscalar(Turns | summarize max(At)); Turns | where At == newest", "", "one value, not a list")]
    [InlineData("Turns\n| join (Nodes | take 9) on Id\n| take 5", "K7 Breaks 2", "a join that does not say its kind, on its own line")]
    [InlineData("Turns | join hint.strategy=broadcast kind=leftouter (Nodes) on Id | take 5", "", "a join's kind after a hint")]
    [InlineData("let a = Turns | where At > ago(1d); a | union a | take 5", "K4 Look 1", "a costly name used twice")]
    [InlineData("let a = materialize(Turns | where At > ago(1d)); a | union a | take 5", "", "a costly name kept")]
    [InlineData("let a = Turns | where At > ago(1d); a | take 5", "", "a costly name used once")]
    [InlineData("Turns | extend one = 1 | join kind=inner (Nodes | extend one = 1) on one | take 5", "K8 Look 1,K8 Look 1", "everything paired with everything")]
    [InlineData("Turns | where tolower(Name) == 'blu' | take 5", "K9 Look 1", "the case changed on every row")]
    [InlineData("Turns | where Name contains 'blu' | take 5", "K9 Look 1", "part of a word looked for")]
    [InlineData("search 'blu' | take 5", "K9 Look 1", "every column searched")]
    [InlineData("Turns | where Name has 'blu'", "K14 Look 1", "no end")]
    [InlineData("Turns // join (Nodes) contains\n| where Name == \"a join (b) \\\" contains\" or Name == @'c:\\ contains' | take 5", "", "words inside a comment and strings")]
    public void EachRuleIsSeenWhereItIsBrokenAndNowhereElse(string query, string expected, string equivalenceClass)
        => Assert.True(expected == string.Join(",", QueryRules.Read(query).Select(each => $"{each.Rule} {(each.Breaks ? "Breaks" : "Look")} {each.Line}")), equivalenceClass);

    // Only a query of this database's own is sent to the cluster, since what a chat was fooled into passing on would run there as the function app.
    [Theory]
    [InlineData(".drop table Turns", "a command")]
    [InlineData("// a note\n.drop table Turns", "a command beneath a comment")]
    [InlineData("print 1 <| .drop table Turns", "a command given a query")]
    [InlineData("externaldata(a: string) ['https://example.com']", "outside data")]
    [InlineData("evaluate http_request('https://example.com')", "a call out")]
    [InlineData("Turns | evaluate infer_storage_schema(dynamic({}))", "a plugin nobody has named")]
    [InlineData("cluster('other').database('b').Turns | take 1", "another cluster")]
    [InlineData("", "nothing")]
    public async Task WhatIsNotAQueryOfThisDatabaseIsNeverSent(string query, string equivalenceClass)
    {
        int sent = 0;
        var answer = await new ValidateQuery((_, _) => { sent++; return Task.FromResult(""); }).ValidateAsync(new() { ["query"] = query }, default);

        Assert.True(sent == 0 && !(bool)answer!["passed"]! && answer["notChecked"] is not null, equivalenceClass);
    }

    // A pass needs both readings: a plan that names an error, or none given, is never a pass, however clean the text.
    [Theory]
    [InlineData("""[["QueryText","text","x"],["RelopTree","json","{}"],["QueryPlan","json","{\"TotalRowCount\":4200}"]]""", true, null, 4200L, "a plan made")]
    [InlineData("""[["QueryText","text","x"],["Error","text","Semantic error: 'Nme' is not a column\nat 1"]]""", false, "Semantic error: 'Nme' is not a column", null, "a name that is not there")]
    [InlineData("[]", false, null, null, "no plan given")]
    public async Task APassNeedsDataExplorersReadingToo(string rows, bool passed, string? error, long? held, string equivalenceClass)
    {
        string? sent = null;
        var answer = await new ValidateQuery((command, _) =>
        {
            sent = command;
            return Task.FromResult("{\"Tables\":[{\"TableName\":\"T\",\"Columns\":[{\"ColumnName\":\"ResultType\"},{\"ColumnName\":\"Format\"},{\"ColumnName\":\"Content\"}],\"Rows\":" + rows + "}]}");
        }).ValidateAsync(new() { ["query"] = "Turns | take 5" }, default);

        Assert.Equal(".show queryplan <| Turns | take 5", sent);
        Assert.True((bool)answer!["passed"]! == passed && (string?)answer["error"] == error && (long?)answer["rowsHeld"] == held, equivalenceClass);
    }

    // Making a plan works out every toscalar and every table an in looks in, one for 41 seconds on the live eve, so both are read to no rows; what is changed
    // beyond them would have a good query called wrong.
    [Theory]
    [InlineData("let a = toscalar(T | summarize max(At)); T | where At == a", "let a = toscalar(T | summarize max(At) | take 0); T | where At == a", "a toscalar")]
    [InlineData("T | where At > toscalar(T | where Id != toscalar(U | count) | count)", "T | where At > toscalar(T | where Id != toscalar(U | count | take 0) | count | take 0)", "one inside another")]
    [InlineData("T | where Id in (U | project Id) or Id !in~ ((U | project Id))", "T | where Id in (U | project Id | take 0) or Id !in~ ((U | project Id) | take 0)", "a table looked in, bare and in brackets of its own")]
    [InlineData("let u = materialize(U | project Id); T | where Id in (u)", "let u = materialize(U | project Id); T | where Id in (u | take 0)", "a table looked in by its name")]
    [InlineData("let u = dynamic(['a|b']); T | where Id in (u) or Id in ('a|b', 'c)')", "let u = dynamic(['a|b']); T | where Id in (u) or Id in ('a|b', 'c)')", "lists of values, which can't be cut short")]
    [InlineData("print 'toscalar(T)' // toscalar(T)", "print 'toscalar(T)' // toscalar(T)", "the word in a string and a comment")]
    [InlineData("T | where At == toscalar(T", "T | where At == toscalar(T", "a bracket never closed, for Data Explorer to refuse")]
    public void AskingForAPlanLeavesNothingToRun(string query, string expected, string equivalenceClass)
        => Assert.True(expected == QueryRules.WithNothingToRun(query), $"{equivalenceClass}: {QueryRules.WithNothingToRun(query)}");

    // A count left without its value is refused by Data Explorer for that alone, so the query is said to be not checked and never wrong.
    [Theory]
    [InlineData("let n = toscalar(T | count); T | take n", true, "a count this check took away")]
    [InlineData("T | take Id", false, "a count that never was one")]
    public async Task AValueThisCheckTookAwayIsNotTheQuerysFault(string query, bool takenAway, string equivalenceClass)
    {
        const string Refused = "Relop semantic error: SEM0031: take: take count must be a constant long value";
        var answer = await new ValidateQuery((_, _) => Task.FromResult("{\"Tables\":[{\"TableName\":\"T\",\"Columns\":[{\"ColumnName\":\"ResultType\"},{\"ColumnName\":\"Format\"},{\"ColumnName\":\"Content\"}],\"Rows\":[[\"Error\",\"text\",\"" + Refused + "\"]]}]}"))
            .ValidateAsync(new() { ["query"] = query }, default);

        Assert.True(!(bool)answer!["passed"]! && (answer["error"] is null) == takenAway && (answer["notChecked"] is not null) == takenAway, equivalenceClass);
    }

    // Whatever else a plan runs, the cluster is told to give it up; no other command is cut short.
    [Theory]
    [InlineData(".show queryplan <| Turns | take 5", "5s", "a plan")]
    [InlineData(".set-or-append Turns <| print 1", null, "a write, which may take longer")]
    public async Task ThePlanIsGivenUpByTheClusterItself(string command, string? limit, string equivalenceClass)
    {
        var kusto = new RoutedKustoScript().Reply(_ => true, 200, "{}");
        var client = new NonRetryingKustoClient(new HttpClient(kusto), new ScopeEchoCredential(), "https://evedec.westus3.kusto.windows.net", "evededb");

        await DataExplorerCalls.Over(client, client).Command(command, default);

        var sent = System.Text.Json.Nodes.JsonNode.Parse(Assert.Single(kusto.Sent).Body)!;
        Assert.True(limit == (string?)sent["properties"]?["Options"]?["servertimeout"], equivalenceClass);
    }

    // A stopped or busy cluster leaves the rules read from the text standing, and says why the other half is missing.
    [Fact]
    public async Task ARefusalOfThePlanKeepsWhatTheTextShowed()
    {
        var answer = await new ValidateQuery((_, _) => throw new InvalidOperationException("Azure Data Explorer refused it (400): no")).ValidateAsync(new() { ["query"] = "A | join (B) on Id | take 5" }, default);

        Assert.Equal("Azure Data Explorer refused it (400): no", (string?)answer!["notChecked"]);
        Assert.Equal("K7", (string?)Assert.Single(answer["findings"]!.AsArray())!["rule"]);
    }
}
