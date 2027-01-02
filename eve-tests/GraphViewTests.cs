using System.Diagnostics;
using System.Text.Json;
using maas.Data;
using maas.Providers;
using maas.Deploy;

namespace maas.Tests;

[CollectionDefinition(nameof(GraphBrowserCollection), DisableParallelization = true)]
public sealed class GraphBrowserCollection { }

// The Graph view's readers, its wire format and the page that draws it; an empty read, a failed read and no store
// stay three states: decision-a-failed-read-is-not-an-empty-result.
[Collection(nameof(GraphBrowserCollection))]
public sealed class GraphViewTests
{
    private static GraphSnapshotNode Node(string id, string type = "Entity", string label = "") =>
        new(id, label.Length == 0 ? id : label, type, id.ToLowerInvariant(), "Candidate", 0.9, 3,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, new Dictionary<string, string>());

    private static GraphSnapshotEdge Edge(string id, string from, string to, string type = "mentions") =>
        new(id, from, to, type, "Candidate", 0.9, 2, DateTimeOffset.UnixEpoch, new Dictionary<string, string>());

    // ---- the four states stay four states --------------------------------------------------------

    // A read that succeeded with nothing, a read that failed and no store at all are three claims with three remedies: decision-a-failed-read-is-not-an-empty-result.
    [Fact]
    public void EachOutcomeKeepsItsOwnState()
    {
        var empty = GraphSnapshot.FromRead([], [], truncated: false, readAt: DateTimeOffset.UnixEpoch);
        var failed = GraphSnapshot.Failed("Graph query failed: 401 Unauthorized.");
        var notConfigured = GraphSnapshot.NotConfigured("No graph store is configured.");
        var ready = GraphSnapshot.FromRead([Node("a")], [], truncated: false, readAt: DateTimeOffset.UnixEpoch);

        Assert.Equal(GraphSnapshotState.Empty, empty.State);
        Assert.Equal(GraphSnapshotState.Failed, failed.State);
        Assert.Equal(GraphSnapshotState.NotConfigured, notConfigured.State);
        Assert.Equal(GraphSnapshotState.Ready, ready.State);

        var states = new[] { empty.State, failed.State, notConfigured.State, ready.State };
        Assert.Equal(4, states.Distinct().Count());
    }

    // The specific mistake this forbids: constructing Ready with an empty collection, which renders
    // as a blank canvas that claims to be a successful drawing of a graph.
    [Fact]
    public void ASuccessfulReadWithNoNodesIsEmptyRatherThanReady()
    {
        var snapshot = GraphSnapshot.FromRead([], [Edge("e1", "a", "b")], truncated: true, readAt: DateTimeOffset.UnixEpoch);

        Assert.Equal(GraphSnapshotState.Empty, snapshot.State);
        Assert.Empty(snapshot.Edges);
        Assert.False(snapshot.Truncated);
    }

    // ---- filters come from the data ---------------------------------------------------------------

    // There is one node type today and the design expects several, so the filter offers whatever types the data carries.
    [Fact]
    public void TypeVocabulariesAreDerivedFromTheSnapshot()
    {
        var snapshot = GraphSnapshot.FromRead(
            [Node("a", "Person"), Node("b", "Entity"), Node("c", "person")],
            [Edge("e1", "a", "b", "knows"), Edge("e2", "b", "c", "knows"), Edge("e3", "a", "c", "mentions")],
            truncated: false,
            readAt: DateTimeOffset.UnixEpoch);

        Assert.Equal(["Entity", "Person"], snapshot.NodeTypes);
        Assert.Equal(["knows", "mentions"], snapshot.EdgeTypes);
    }

    // ---- the wire format --------------------------------------------------------------------------

    // Attributes cross as JSON data, never interpolated into script: decision-the-graph-view-receives-data-never-markup.
    // The serializer keeps attributes as data for the renderer to display safely.
    [Fact]
    public void AttributesAreSentAsDataSoTheHoverCardCanShowThem()
    {
        var node = new GraphSnapshotNode(
            "n1", "Ada", "Person", "ada", "Candidate", 0.8, 4,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
            new Dictionary<string, string> { ["born"] = "1815" });

        string json = GraphSnapshotJson.Serialize(
            GraphSnapshot.FromRead([node], [], false, DateTimeOffset.UnixEpoch));

        Assert.Contains("\"attributes\"", json, StringComparison.Ordinal);
        Assert.Contains("1815", json);
        Assert.Contains("\"Ada\"", json);
    }

    // The page reads the state in lower case, so the snapshot names it that way or the page shows the wrong message.
    [Fact]
    public void TheEnvelopeNamesItsStateInLowerCase()
    {
        Assert.Contains("\"state\":\"failed\"", GraphSnapshotJson.Serialize(GraphSnapshot.Failed("x")));
        Assert.Contains("\"state\":\"empty\"", GraphSnapshotJson.Serialize(GraphSnapshot.FromRead([], [], false, DateTimeOffset.UnixEpoch)));
        Assert.Contains("\"state\":\"notconfigured\"", GraphSnapshotJson.Serialize(GraphSnapshot.NotConfigured("x")));
    }

    // A label has to survive as data, quotes and angle brackets included, rather than be escaped by hand at a call site.
    [Fact]
    public void AHostileLabelSurvivesAsDataRatherThanBecomingScript()
    {
        string hostile = "</script><img src=x onerror=\"alert('x')\">";

        string json = GraphSnapshotJson.Serialize(GraphSnapshot.FromRead(
            [Node("n1", "Entity", hostile)], [], false, DateTimeOffset.UnixEpoch));

        using var document = JsonDocument.Parse(json);
        string? roundTripped = document.RootElement.GetProperty("nodes")[0].GetProperty("label").GetString();

        Assert.Equal(hostile, roundTripped);
    }

    // A node whose label is blank would otherwise render as an unlabelled dot with no way to find
    // out what it is without clicking every one.
    [Fact]
    public void ANodeWithNoLabelFallsBackToItsId()
    {
        string json = GraphSnapshotJson.Serialize(GraphSnapshot.FromRead(
            [new GraphSnapshotNode("n1", "   ", "Entity", "k", "Candidate", 1, 1,
                DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, new Dictionary<string, string>())],
            [], false, DateTimeOffset.UnixEpoch));

        using var document = JsonDocument.Parse(json);
        Assert.Equal("n1", document.RootElement.GetProperty("nodes")[0].GetProperty("label").GetString());
    }

    private static string KustoResponse(string[] columns, params object?[][] rows)
    {
        var table = new
        {
            TableKind = "PrimaryResult",
            Columns = columns.Select(name => new { ColumnName = name, DataType = "string" }).ToArray(),
            Rows = rows
        };

        return JsonSerializer.Serialize(new { Tables = new[] { table } });
    }

    // The nodes are read in one aggregate query with their counts kept, so opening Graph costs one read.
    [Fact]
    public async Task Nodes_reader_runs_one_aggregate_read_and_preserves_counts()
    {
        string response = KustoResponse(
            ["name", "Turns", "Occurrences", "First", "Last", "Author"],
            ["dog", 2, 3, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "Both"]);
        var queries = new List<string>();
        var reader = new GraphNodesReader((query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(response);
        });

        var snapshot = await reader.ReadSnapshotAsync();
        var dog = Assert.Single(snapshot.Nodes);

        Assert.Single(queries);
        Assert.Equal(reader.BuildNodesQuery(), queries[0]);
        Assert.Contains("let authors = Nodes", queries[0], StringComparison.Ordinal);
        Assert.Contains("NodeFirstAndLastSeen", queries[0], StringComparison.Ordinal);
        Assert.Contains("by Id = NodeId", queries[0], StringComparison.Ordinal);
        Assert.Contains("First = FirstSeen, Last = LastSeen", queries[0], StringComparison.Ordinal);
        Assert.Equal(2, dog.Turns);
        Assert.Equal(3, dog.Occurrences);
        Assert.Equal("Both", dog.Author);
    }

    // A node's turns come back with their TurnId and prompt, so a node can be traced to what was said.
    [Fact]
    public async Task Node_turn_details_read_mention_provenance_and_keep_the_same_turn_output()
    {
        string response = KustoResponse(["TurnId", "Prompt"], ["turn-1", "dog runs"]);
        var queries = new List<string>();
        var reader = new GraphNodesReader((query, _) =>
        {
            queries.Add(query);
            return Task.FromResult(response);
        });

        var turns = await reader.ReadNodeTurnsAsync("dog");

        Assert.Equal("turn-1", Assert.Single(turns).TurnId);
        Assert.Equal("dog runs", turns[0].Prompt);
        Assert.Contains("let turnIds = Nodes", queries[0], StringComparison.Ordinal);
        Assert.Contains("where NodeId in (\"dog\")", queries[0], StringComparison.Ordinal);
        Assert.Contains("where Role == \"Exchange\"", queries[0], StringComparison.Ordinal);
    }

    // A node's size follows how many turns named it, so the most talked-about things are the biggest.
    [Fact]
    public async Task Node_snapshot_sizes_by_turns_draws_no_lines_and_has_plain_legend()
    {
        var reader = new GraphNodesReader((_, _) => Task.FromResult(KustoResponse(
            ["name", "Turns", "Occurrences", "First", "Last", "Author"],
            ["dog", 2, 3, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "Both"])));
        var snapshot = await reader.ReadSnapshotAsync();

        string json = GraphSnapshotJson.Serialize(snapshot.ToGraphSnapshot());
        using var document = JsonDocument.Parse(json);
        var drawnDog = Assert.Single(document.RootElement.GetProperty("nodes").EnumerateArray());
        Assert.Equal(2, drawnDog.GetProperty("turns").GetInt64());
        Assert.Equal(GraphNodeSizing.ValueForTurns(2), drawnDog.GetProperty("value").GetDouble());
        Assert.Equal("both", drawnDog.GetProperty("author").GetString());
        var bothSwatch = document.RootElement.GetProperty("authorLegend").EnumerateArray()
            .Single(swatch => swatch.GetProperty("bucket").GetString() == "both");
        Assert.Equal(
            GraphNodeAuthors.Swatches.Single(swatch => swatch.Author == "Both").Color,
            bothSwatch.GetProperty("color").GetString());
        Assert.Empty(document.RootElement.GetProperty("links").EnumerateArray());
        Assert.Equal(
            ["User", "Eve", "Both"],
            document.RootElement.GetProperty("authorLegend").EnumerateArray()
                .Select(swatch => swatch.GetProperty("meaning").GetString()!).ToArray());
    }

    // A user chosen on the header row narrows nodes, trails and each one's turns to the turns that person spoke; no user reads everyone's.
    [Theory]
    [InlineData("ash-oid", true)] // one person's graph
    [InlineData(null, false)] // All users
    public void TheGraphReadsOnlyTheChosenUsersTurns(string? userId, bool narrowed)
    {
        string[]? userIds = userId is null ? null : [userId];
        var nodes = new GraphNodesReader((_, _) => Task.FromResult(string.Empty), userIds: userIds);
        var trails = new GraphTrailsReader((_, _) => Task.FromResult(string.Empty), userIds: userIds);

        foreach (string query in new[] { nodes.BuildNodesQuery(), nodes.BuildNodeTurnsQuery("dog"), trails.BuildTrailsQuery(), trails.BuildTrailOccurrencesQuery("dog", "park") })
        {
            Assert.Equal(narrowed, query.Contains("let userTurns = Transcripts | where (UserId == \"ash-oid\" or (isempty(UserId) and tostring(Payload.UserId) == \"ash-oid\"))", StringComparison.Ordinal));
            Assert.Equal(narrowed, query.Contains("| where TranscriptId in (userTurns)", StringComparison.Ordinal));
        }
    }

    // The page reads only the person's own words, for one user and for everyone, so the model's answers never swell it or echo back.
    [Theory]
    [InlineData("ash-oid")] // one person's graph
    [InlineData(null)] // All users
    public void TheGraphReadsOnlyWhatThePersonSaid(string? userId)
    {
        string[]? userIds = userId is null ? null : [userId];
        var nodes = new GraphNodesReader((_, _) => Task.FromResult(string.Empty), userIds: userIds);
        var trails = new GraphTrailsReader((_, _) => Task.FromResult(string.Empty), userIds: userIds);

        foreach (string query in new[] { nodes.BuildNodesQuery(), nodes.BuildNodeTurnsQuery("dog"), trails.BuildTrailsQuery(), trails.BuildTrailOccurrencesQuery("dog", "park") })
        {
            Assert.Contains("| where isempty(Author) or tolower(Author) == \"user\"", query, StringComparison.Ordinal);
        }
        Assert.Equal(userId is null, nodes.BuildNodesQuery().Contains("| join kind=inner authors on Id", StringComparison.Ordinal));
    }

    // A word excluded after it was said leaves the graph where it is read, before a plural is counted under its singular; an edge goes with either
    // end or its verb, and a place's "in" stays.
    [Theory]
    [InlineData("ash-oid")] // one person's graph
    [InlineData(null)] // All users
    public void AnExcludedWordIsLeftOutWhereTheGraphIsRead(string? userId)
    {
        string[]? userIds = userId is null ? null : [userId];
        var joined = new Dictionary<string, string> { ["dogs"] = "dog" };
        string node = ExcludedWordsTable.LeaveOut("NodeId");
        string nodes = new GraphNodesReader((_, _) => Task.FromResult(string.Empty), userIds: userIds, joined: joined).BuildNodesQuery();
        string trails = new GraphTrailsReader((_, _) => Task.FromResult(string.Empty), userIds: userIds, joined: joined).BuildTrailsQuery();
        var asked = new System.Text.Json.Nodes.JsonObject { ["node"] = "dog" };

        Assert.All([nodes, GraphKinds.Query("ash-oid"), OperationalAnswer.NodesQuery(asked)], query => Assert.Contains(node, query, StringComparison.Ordinal));
        Assert.All([trails, OperationalAnswer.EdgesQuery(asked)!], query => Assert.Contains(ExcludedWordsTable.LeaveOutEdges, query, StringComparison.Ordinal));
        Assert.True(trails.IndexOf(ExcludedWordsTable.LeaveOutEdges, StringComparison.Ordinal) < trails.IndexOf("| extend SourceId = coalesce", StringComparison.Ordinal));
        Assert.Contains("Type == \"in\" or", ExcludedWordsTable.LeaveOutEdges, StringComparison.Ordinal);
    }

    // A trail's opacity follows how often it was walked against the most walked, so a strong link reads as strong.
    [Theory]
    [InlineData(1, 1, 1.0)]     // a page where nothing was walked twice draws everything solid
    [InlineData(40, 40, 1.0)]   // the most walked is solid
    [InlineData(1, 40, 0.309)]  // walked once beside a trail walked forty times is faint
    [InlineData(10, 40, 0.699)] // in between rises on a log scale, not a straight line
    public void A_trail_is_as_solid_as_it_is_walked(long count, long mostWalked, double opacity)
        => Assert.Equal(opacity, GraphStrength.Opacity(count, mostWalked), 3);

    // Each node carries its count and its strength against the most walked, so the page can draw both.
    [Fact]
    public async Task Each_node_carries_its_count_and_strength_against_the_most_walked()
    {
        var reader = new GraphNodesReader((_, _) => Task.FromResult(KustoResponse(
            ["name", "Turns", "Occurrences", "First", "Last", "Author"],
            ["dog", 8, 9, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "Both"],
            ["blu", 1, 1, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "User"])));
        var snapshot = await reader.ReadSnapshotAsync();

        using var document = JsonDocument.Parse(GraphSnapshotJson.Serialize(snapshot.ToGraphSnapshot()));
        var nodes = document.RootElement.GetProperty("nodes").EnumerateArray().ToDictionary(node => node.GetProperty("id").GetString()!);
        Assert.Equal(8, nodes["dog"].GetProperty("count").GetInt64());
        Assert.Equal(1.0, nodes["dog"].GetProperty("strength").GetDouble());
        Assert.Equal(GraphStrength.Opacity(1, 8), nodes["blu"].GetProperty("strength").GetDouble());
    }

    // A row with no author is the person's, as rows written before authors were recorded are.
    [Fact]
    public async Task Blank_author_is_read_as_user()
    {
        var reader = new GraphNodesReader((_, _) => Task.FromResult(KustoResponse(
            ["name", "Turns", "Occurrences", "First", "Last", "Author"],
            ["dog", 1, 1, "2026-10-10T00:00:00Z", "2026-10-10T00:00:00Z", ""])));

        var snapshot = await reader.ReadSnapshotAsync();

        Assert.Equal("User", Assert.Single(snapshot.Nodes).Author);
    }

    // An empty graph and a failed read are different states, and a failure keeps its whole error, so nothing remembered is never confused with a broken read.
    [Fact]
    public async Task Empty_nodes_and_failed_reads_keep_distinct_states_and_full_errors()
    {
        var emptyReader = new GraphNodesReader((_, _) => Task.FromResult(KustoResponse([], [])));
        var empty = await emptyReader.ReadSnapshotAsync();
        Assert.Equal(GraphSnapshotState.Empty, empty.State);
        Assert.Equal(GraphSnapshotState.Empty, empty.ToGraphSnapshot().State);

        const string fullError = "Kusto query failed: 400 General_BadRequest; complete KQL diagnostic body";
        var failedReader = new GraphNodesReader((_, _) => Task.FromException<string>(new InvalidOperationException(fullError)));
        var failed = await failedReader.ReadSnapshotAsync();
        Assert.Equal(GraphSnapshotState.Failed, failed.State);
        Assert.Contains(fullError, failed.Reason, StringComparison.Ordinal);
        Assert.Equal(GraphSnapshotState.Failed, failed.ToGraphSnapshot().State);
    }

    // A node's detail shows who said it, how often, when in Central time and each turn, so it can be checked against Transcript.
    [Fact]
    public void A_node_detail_has_author_counts_central_timestamps_and_each_prompt_turn()
    {
        var node = new GraphNodeSummary(
            "dog", 2, 3,
            DateTimeOffset.Parse("2026-10-12T00:00:00Z"),
            DateTimeOffset.Parse("2026-10-12T03:00:00Z"),
            "Eve");
        var detail = GraphNodeDetails.ForNode(
            node,
            [new GraphNodeTurn("turn-1", "dog ran"), new GraphNodeTurn("turn-2", "dog listened")],
            time => DisplayTimeZoneSettings.Format(time, "America/Chicago", "yyyy-MM-dd HH:mm:ss"));

        Assert.Equal("dog", detail.Title);
        Assert.Contains(detail.Rows, row => row.Label == "Speaker" && row.Text == "Eve");
        Assert.Contains(detail.Rows, row => row.Label == "Transcripts" && row.Text == "2");
        Assert.Contains(detail.Rows, row => row.Label == "Occurrences" && row.Text == "3");
        Assert.Contains(detail.Rows, row => row.Label == "First seen" && row.Text == "2026-10-11 19:00:00 CDT");
        Assert.Contains(detail.Rows, row => row.Label == "Last seen" && row.Text == "2026-10-11 22:00:00 CDT");
        Assert.Contains(detail.Rows, row => row.Label == "TranscriptId" && row.Text == "turn-1");
        Assert.Contains(detail.Rows, row => row.Label == "Prompt" && row.Text == "dog listened");
    }

    private static string EdgeAggregateResponse(params object?[][] rows) => KustoResponse(
        ["SourceId", "TargetId", "Type", "RelationshipCount", "Latest", "HasUser", "HasEve", "HasUnknown"],
        rows);

    // Repeated relationships make one trail weighted by how often, so a link said twice is drawn once and stronger.
    [Fact]
    public async Task Repeated_relationship_rows_make_one_directed_trail_with_exact_weight()
    {
        var reader = new GraphTrailsReader((_, _) => Task.FromResult(EdgeAggregateResponse(
            ["dog", "park", "visits", 2, "2026-10-12T10:00:00Z", 1, 0, 0])));

        var result = await reader.ReadSnapshotAsync();
        var trail = Assert.Single(result.Trails);

        Assert.Equal(2, trail.Weight);
        Assert.Equal("visits", trail.Label);
        Assert.Equal([GraphNodeAuthors.User], trail.Authors);
        Assert.Equal(2, result.Relationships);
    }

    // A link each way is two trails, and one both people walked is both people's, so direction and authorship are kept.
    [Fact]
    public async Task Opposite_directions_are_separate_trails_and_mixed_authors_use_both()
    {
        var reader = new GraphTrailsReader((_, _) => Task.FromResult(EdgeAggregateResponse(
            ["dog", "park", "visits", 2, "2026-10-12T10:00:00Z", 1, 1, 0],
            ["park", "dog", "knows", 1, "2026-10-12T11:00:00Z", 0, 1, 0])));

        var result = await reader.ReadSnapshotAsync();

        Assert.Equal(2, result.Trails.Count);
        var mixed = Assert.Single(result.Trails, trail => trail.SourceId == "dog");
        Assert.Equal([GraphNodeAuthors.User, GraphNodeAuthors.Eve], mixed.Authors);
        Assert.Contains(result.Trails, trail => trail.SourceId == "park" && trail.TargetId == "dog");

        var nodes = new GraphNodesSnapshot(
            GraphSnapshotState.Ready,
            [new GraphNodeSummary("dog", 1, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "User"),
             new GraphNodeSummary("park", 1, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "Eve")],
            null,
            DateTimeOffset.UnixEpoch);
        using var document = JsonDocument.Parse(GraphSnapshotJson.Serialize(nodes.ToGraphSnapshot(result)));
        var root = document.RootElement;
        Assert.Equal("both", root.GetProperty("links").EnumerateArray()
            .Single(link => link.GetProperty("source").GetString() == "dog").GetProperty("author").GetString());
        Assert.Equal(["User", "Eve", "Both"], root.GetProperty("authorLegend").EnumerateArray()
            .Select(swatch => swatch.GetProperty("meaning").GetString()!).ToArray());
    }

    // A trail is labelled by its most frequent verb and a tie by the most recent, so its label is what is said most.
    [Fact]
    public async Task Most_frequent_verb_wins_and_frequency_ties_use_the_most_recent_verb()
    {
        var reader = new GraphTrailsReader((_, _) => Task.FromResult(EdgeAggregateResponse(
            ["dog", "park", "visits", 4, "2026-10-12T10:00:00Z", 1, 0, 0],
            ["dog", "park", "likes", 2, "2026-10-12T12:00:00Z", 1, 0, 0],
            ["dog", "park", "knows", 3, "2026-10-12T11:00:00Z", 1, 0, 0],
            ["dog", "home", "knows", 3, "2026-10-12T10:00:00Z", 1, 0, 0],
            ["dog", "home", "likes", 3, "2026-10-12T11:00:00Z", 1, 0, 0])));

        var result = await reader.ReadSnapshotAsync();

        Assert.Equal("visits", Assert.Single(result.Trails, trail => trail.TargetId == "park").Label);
        Assert.Equal("likes", Assert.Single(result.Trails, trail => trail.TargetId == "home").Label);
        Assert.Equal(15, result.Relationships);
    }

    // A link from a thing to itself is counted but not drawn, and a node with no links still shows.
    [Fact]
    public async Task Self_walks_are_counted_but_not_drawn_and_nodes_without_edges_remain()
    {
        var selfReader = new GraphTrailsReader((_, _) => Task.FromResult(EdgeAggregateResponse(
            ["dog", "dog", "is", 3, "2026-10-12T10:00:00Z", 1, 0, 0])));
        var selfWalks = await selfReader.ReadSnapshotAsync();

        Assert.Empty(selfWalks.Trails);
        Assert.Equal(3, selfWalks.SelfWalks);
        Assert.Equal(3, selfWalks.Relationships);

        var emptyReader = new GraphTrailsReader((_, _) => Task.FromResult(EdgeAggregateResponse()));
        var emptyEdges = await emptyReader.ReadSnapshotAsync();
        var nodes = new GraphNodesSnapshot(
            GraphSnapshotState.Ready,
            [new GraphNodeSummary("dog", 2, 3, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "User")],
            null,
            DateTimeOffset.UnixEpoch);
        var snapshot = nodes.ToGraphSnapshot(emptyEdges);
        using var document = JsonDocument.Parse(GraphSnapshotJson.Serialize(snapshot));

        Assert.Single(document.RootElement.GetProperty("nodes").EnumerateArray());
        Assert.Empty(document.RootElement.GetProperty("links").EnumerateArray());
        Assert.Equal("1 nodes, 0 edges, current as of 18:00:00 CDT",
            GraphTrailStatus.Format(1, 0, 0, DateTimeOffset.Parse("2026-10-12T23:00:00Z")));
        Assert.Equal("1 nodes, 3 edges, current as of 18:00:00 CDT, 3 self-edges not drawn",
            GraphTrailStatus.Format(1, 3, 3, DateTimeOffset.Parse("2026-10-12T23:00:00Z")));
    }

    // A trail's detail gives each relationship's count, authors and newest turns, so a link can be traced to what was said.
    [Fact]
    public async Task Trail_and_node_details_include_relationship_counts_authors_and_newest_turns()
    {
        var query = string.Empty;
        var reader = new GraphTrailsReader((text, _) =>
        {
            query = text;
            return Task.FromResult(KustoResponse(
                ["Type", "Author", "TurnId", "Prompt", "WalkedAt"],
                ["likes", "User", "turn-old", "old prompt", "2026-10-10T10:00:00Z"],
                ["likes", "Eve", "turn-new", "new prompt", "2026-10-12T10:00:00Z"],
                ["knows", "Eve", "turn-old", "old prompt", "2026-10-10T10:00:00Z"]));
        });
        var trail = new GraphTrailSummary("dog", "park", "likes", 3,
            [GraphNodeAuthors.User, GraphNodeAuthors.Eve], [], DateTimeOffset.UnixEpoch);
        var occurrences = await reader.ReadTrailOccurrencesAsync("dog", "park");
        var detail = GraphTrailDetails.ForTrail(trail, occurrences);

        Assert.StartsWith("Edges", query, StringComparison.Ordinal);
        Assert.Contains("Transcripts", query, StringComparison.Ordinal);
        Assert.Contains(detail.Rows, row => row.Label == "Source" && row.Text == "dog");
        Assert.Contains(detail.Rows, row => row.Label == "Target" && row.Text == "park");
        Assert.Contains(detail.Rows, row => row.Label == "Weight" && row.Text == "3");
        Assert.Contains(detail.Rows, row => row.Label == "likes" && row.Text == "2");
        Assert.Contains(detail.Rows, row => row.Label == "knows" && row.Text == "1");
        Assert.Contains(detail.Rows, row => row.Label == "Authors" && row.Text == "User, Eve");
        Assert.Equal(["turn-new", "turn-old"], detail.Rows.Where(row => row.Label == "TranscriptId").Select(row => row.Text));
        Assert.Contains(detail.Rows, row => row.Label == "Prompt" && row.Text == "new prompt");

        var node = new GraphNodeSummary("dog", 2, 3, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "Both");
        var nodeDetail = GraphNodeDetails.ForNode(node, [], value => value.ToString("O"),
        [
            new GraphSnapshotEdge("out", "dog", "park", "visits", "", 0, 2, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), Weight: 2),
            new GraphSnapshotEdge("in", "home", "dog", "likes", "", 0, 1, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), Weight: 1)
        ]);

        Assert.Contains(nodeDetail.Rows, row => row.Text == "park - visits (2)");
        Assert.Contains(nodeDetail.Rows, row => row.Text == "home - likes (1)");
    }

    // A link whose end is not among the nodes read adds that node rather than dropping the link.
    [Fact]
    public void Missing_edge_endpoints_become_nodes_without_discarding_edges()
    {
        var nodes = new GraphNodesSnapshot(GraphSnapshotState.Ready,
            [new GraphNodeSummary("dog", 2, 3, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "User")],
            null, DateTimeOffset.UnixEpoch);
        var edges = new GraphEdgesSnapshot(GraphSnapshotState.Ready,
            [new GraphTrailSummary("dog", "park", "visits", 2, ["Eve"], [], DateTimeOffset.UnixEpoch)],
            2, 0, null, DateTimeOffset.UnixEpoch);

        var snapshot = nodes.ToGraphSnapshot(edges);

        Assert.Equal(2, snapshot.Nodes.Count);
        Assert.Equal(1, snapshot.AddedEndpointNodes);
        Assert.Equal("Eve", Assert.Single(snapshot.Nodes, node => node.Id == "park").Provenance.Author);
        Assert.Single(snapshot.Edges);
        Assert.Equal(2, snapshot.Relationships);
    }

    // In the page, an added endpoint is drawn as a dot wearing the picture chosen for it, beside the other's icon,
    // and its link keeps its arrow and label, with no script errors.
    [Fact]
    public async Task Browser_draws_a_missing_endpoint_dot_and_keeps_the_edge_arrow_and_label()
    {
        var root = await RenderedInBrowserAsync(BrowserRender.MissingEndpoint);

        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.Empty(root.GetProperty("consoleErrors").EnumerateArray());
        Assert.Equal(2, root.GetProperty("nodes").GetInt32());
        Assert.Equal(2, root.GetProperty("dots").GetInt32());
        Assert.Equal(1, root.GetProperty("lines").GetInt32());
        Assert.Equal(1, root.GetProperty("edgeLabels").GetInt32());
        Assert.Equal(2, root.GetProperty("icons").GetInt32());
        Assert.Equal(2, root.GetProperty("arrowLength").GetInt32());
    }

    // Hiding an author hides its nodes and links in the page, so the author filter shows only what it says.
    [Fact]
    public async Task Browser_hidden_authors_from_the_host_hide_their_nodes_and_edges()
    {
        var root = await RenderedInBrowserAsync(BrowserRender.HideEve);

        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.Equal(1, root.GetProperty("nodes").GetInt32());
        Assert.Equal(0, root.GetProperty("lines").GetInt32());
        Assert.Equal("dog", Assert.Single(root.GetProperty("drawnAuthors").EnumerateArray()).GetString()!.Split('=')[0]);
    }

    // A kind switched off takes its nodes and the lines touching them off the graph, and leaves the rest.
    [Fact]
    public async Task Browser_a_kind_switched_off_takes_its_nodes_and_their_edges_away()
    {
        var root = await RenderedInBrowserAsync(BrowserRender.HideNames);

        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.Equal(0, root.GetProperty("lines").GetInt32());
        Assert.Equal("dog", Assert.Single(root.GetProperty("drawnAuthors").EnumerateArray()).GetString()!.Split('=')[0]);
    }

    // In the page a photo and what it made each wear an icon, and its lines say how they are joined, with no script errors.
    [Fact]
    public async Task Browser_draws_a_photo_with_its_icon_and_links()
    {
        var root = await RenderedInBrowserAsync(BrowserRender.Photo);

        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.Empty(root.GetProperty("consoleErrors").EnumerateArray());
        Assert.Equal(5, root.GetProperty("nodes").GetInt32());
        Assert.Equal(5, root.GetProperty("icons").GetInt32());
        Assert.Equal(5, root.GetProperty("edgeLabels").GetInt32());
    }

    // Every line is one white hairline whoever said it, so the metal is what stands out.
    [Fact]
    public async Task Browser_draws_every_line_as_one_white_hairline()
    {
        static string[] Looks(JsonElement root) => root.GetProperty("looks").EnumerateArray().Select(look => look.GetString()!).ToArray();
        var walked = Looks(await RenderedInBrowserAsync(BrowserRender.MissingEndpoint));
        var photo = Looks(await RenderedInBrowserAsync(BrowserRender.Photo));

        Assert.NotEqual(walked[0].Split(' ')[0], photo[0].Split(' ')[0]);
        Assert.StartsWith("0 rgba(255,255,255,", Assert.Single(walked.Concat(photo).Select(look => look[(look.IndexOf(' ', StringComparison.Ordinal) + 1)..]).Distinct()), StringComparison.Ordinal);
    }

    // A tier switched off takes its own nodes off the graph, whatever kind they are, and leaves the other tiers.
    [Fact]
    public async Task Browser_a_tier_switched_off_takes_its_own_nodes_away()
    {
        var root = await RenderedInBrowserAsync(BrowserRender.HideSilver);

        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.Equal(["bronze", "gold"], root.GetProperty("drawnAuthors").EnumerateArray().Select(node => node.GetString()!.Split('=')[0]));
    }

    // In the page each tier is its metal, with a face, and beside its name what it is alone, since the metal says its tier.
    [Fact]
    public async Task Browser_draws_each_tier_in_its_metal()
    {
        var root = await RenderedInBrowserAsync(BrowserRender.Tiers);

        Assert.Empty(root.GetProperty("errors").EnumerateArray());
        Assert.Empty(root.GetProperty("consoleErrors").EnumerateArray());
        Assert.Equal(3, root.GetProperty("icons").GetInt32());
        // Each says its type where it has one, and two that say the same share one picture.
        Assert.Equal(["noun", "person", "person"], root.GetProperty("badges").EnumerateArray().Select(word => word.GetString()!));
        Assert.Equal(2, root.GetProperty("badgePictures").GetInt32());
        Assert.Equal(TierMetals.All.Select(metal => $"{metal.Tier.ToLowerInvariant()}={metal.Colour}").Order(StringComparer.Ordinal), root.GetProperty("colors").EnumerateArray().Select(each => each.GetString()));
    }

    // The side bar legend and the page draw authors from one list of colours, so they cannot disagree.
    [Fact]
    public void Side_bar_legend_and_page_colours_come_from_one_list()
    {
        var snapshot = GraphSnapshot.FromRead([Node("dog")], [], false, DateTimeOffset.UnixEpoch) with { TrailMode = true };

        var legend = GraphSnapshotJson.LegendFor(snapshot);
        using var payload = JsonDocument.Parse(GraphSnapshotJson.Serialize(snapshot));

        Assert.Equal(["user", "eve", "both"], legend.Select(entry => entry.Bucket).ToArray());
        Assert.Equal(GraphNodeAuthors.Swatches.Select(swatch => swatch.Color).ToArray(), legend.Select(entry => entry.Color).ToArray());
        Assert.Equal(legend.Select(entry => entry.Bucket).ToArray(),
            payload.RootElement.GetProperty("authorLegend").EnumerateArray().Select(entry => entry.GetProperty("bucket").GetString()!).ToArray());
    }

    // A node says what it is: the person by their own node, a location and a name as they were read, and anything else a noun.
    [Theory]
    [InlineData("alex", GraphKinds.You, "name")]
    [InlineData("user", GraphKinds.Noun, "noun")]       // the plain word, which once wore the person's icon
    [InlineData("eve", GraphKinds.Name, "name")]        // eve, a name like any other
    [InlineData("texas", GraphKinds.Location, "location")]
    [InlineData("rex", GraphKinds.Name, "name")]
    [InlineData("dog", GraphKinds.Noun, "noun")]
    public void EachNodeSaysWhatItIs(string node, string kind, string badge)
    {
        var read = GraphKinds.WithPerson(GraphKinds.Read(KustoTable.Read(KustoResponse(["Id", "Kind"],
            [["texas", GraphKinds.Location], ["rex", GraphKinds.Name], ["eve", GraphKinds.Name], ["alex", GraphKinds.Name], ["user", GraphKinds.Noun]]))), "Alex Rivera");

        using var drawn = JsonDocument.Parse(GraphSnapshotJson.Serialize(GraphSnapshot.FromRead([Node(node)], [], false, DateTimeOffset.UnixEpoch) with { Kinds = read }));
        using var unread = JsonDocument.Parse(GraphSnapshotJson.Serialize(GraphSnapshot.FromRead([Node(node)], [], false, DateTimeOffset.UnixEpoch)));

        Assert.Equal(kind, drawn.RootElement.GetProperty("nodes")[0].GetProperty("kind").GetString());
        var shown = Assert.Single(drawn.RootElement.GetProperty("kinds").EnumerateArray());
        Assert.Equal((kind, badge), (shown.GetProperty("name").GetString(), shown.GetProperty("badge").GetString()));
        Assert.Empty(unread.RootElement.GetProperty("kinds").EnumerateArray());
    }

    // A Silver or Gold node says its type in place of its kind's word, but for the person's own; a Bronze one and one eve could not type have none.
    [Theory]
    [InlineData("rex", "Gold", "animal", "animal")]
    [InlineData("rex", "Silver", "other", "")]        // no type eve knows
    [InlineData("rex", "Bronze", "animal", "")]       // the Silver beside it says nothing of it
    [InlineData("alex", "Gold", "person", "")]        // the person's own node
    public void ASilverOrGoldNodeSaysItsType(string node, string tier, string type, string badge)
    {
        var snapshot = GraphSnapshot.FromRead([Node(node) with { Tier = tier }], [], false, DateTimeOffset.UnixEpoch)
            with { Kinds = new Dictionary<string, string> { ["alex"] = GraphKinds.You }, Types = Typed((tier == "Bronze" ? "Silver" : tier, node, type)) };

        using var drawn = JsonDocument.Parse(GraphSnapshotJson.Serialize(snapshot));

        Assert.Equal(badge, drawn.RootElement.GetProperty("nodes")[0].GetProperty("badge").GetString());
    }

    // The person's node is the one of their own name, whole before its first word, and nobody's when nothing they said made one.
    [Theory]
    [InlineData("Alex Rivera", "alex", "alex", "the first name")]
    [InlineData("Alex Rivera", "alex,alex rivera", "alex rivera", "the whole name, over the first")]
    [InlineData("Alex Rivera", "rivera,user", "", "a family name and the word user, neither of them the person")]
    [InlineData("", "alex", "", "a person whose name is not known")]
    public void ThePersonIsTheNodeOfTheirOwnName(string personName, string nodes, string expected, string equivalenceClass)
    {
        var read = GraphKinds.WithPerson(nodes.Split(',').ToDictionary(node => node, _ => GraphKinds.Name), personName)!;

        Assert.True(expected == string.Join(",", read.Where(pair => pair.Value == GraphKinds.You).Select(pair => pair.Key)), equivalenceClass);
    }

    // Button 14 and buttons 5 stood apart on the graph: a plural goes under its singular where both were said, and only as a word, never a name.
    [Theory]
    [InlineData("button", "buttons", true)]
    [InlineData("city", "cities", true)]        // the y changes
    [InlineData("box", "boxes", true)]          // the plural adds es
    [InlineData("shoe", "shoes", true)]         // ends as an es plural does, and is not one
    [InlineData("knife", "knives", true)]       // the f changes
    [InlineData("child", "children", true)]     // no rule makes it
    [InlineData("glass", "glasses", false)]     // a plural that is a thing of its own
    [InlineData("princes", "princess", false)]  // a double s is no plural
    [InlineData("rex", "rexs", false)]          // a name is never cut
    [InlineData("texa", "texas", false)]        // nor a place
    [InlineData("alex", "alexs", false)]        // the person's own node takes no plural
    public void AWordAndItsPluralAreOneNode(string singular, string plural, bool joined)
    {
        var kinds = new Dictionary<string, string> { [singular] = singular == "alex" ? GraphKinds.You : GraphKinds.Noun, [plural] = plural switch { "rexs" => GraphKinds.Name, "texas" => GraphKinds.Location, _ => GraphKinds.Noun } };

        Assert.Equal(joined ? new Dictionary<string, string> { [plural] = singular } : [], PluralForms.Joined(kinds));
        // And the other way, for finding what stands under the plural.
        if (joined)
            Assert.Contains(plural, PluralForms.PluralsOf(singular));
    }

    // The drawing counts both words in Data Explorer, so a turn that said both counts once; a search for either finds the node, a picture chosen for
    // the plural stays on it, and pressed it says both words and reads the turns of both.
    [Fact]
    public async Task APluralIsCountedFoundAndPressedUnderItsSingular()
    {
        var asked = new List<string>();
        Task<string> Text(string query, CancellationToken _)
        {
            asked.Add(query);
            return Task.FromResult(query.Contains("Turns = tolong(dcount", StringComparison.Ordinal)
                ? KustoResponse(["name", "Turns", "Occurrences", "First", "Last", "Author", "Rank", "Words"], ["button", 3, 4, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "User", 0, "[\"buttons\",\"button\"]"])
                : query.Contains("RelationshipCount", StringComparison.Ordinal) ? EdgeAggregateResponse()
                : KustoResponse(["TurnId", "Prompt"], ["turn-1", "two buttons"]));
        }
        var tools = new maas.Functions.OperationalTools(
            (query, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(query.Contains("Places", StringComparison.Ordinal)
                ? KustoResponse(["Id", "Kind"], ["button", GraphKinds.Noun], ["buttons", GraphKinds.Noun]) : KustoResponse([], []))),
            Text, readPortraits: (_, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["buttons"] = "picture" }));

        var drawing = await tools.GetGraphDrawingAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "u1", ["search"] = "buttons" }, default);
        var pressed = await tools.GetGraphSelectionAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "u1", ["node"] = "button" }, default);

        Assert.Equal("""["button","buttons"]""", drawing!["snapshot"]!["nodes"]![0]!["saidAs"]!.ToJsonString());
        Assert.Equal("""["button"]""", drawing["filter"]!["matchedIds"]!.ToJsonString());
        Assert.Equal("""{"button":"picture"}""", drawing["snapshot"]!["portraits"]!.ToJsonString());
        Assert.Contains(asked, query => query.ReplaceLineEndings("\n").Contains("| extend NodeId = coalesce(tostring(dynamic({\"buttons\":\"button\"})[NodeId]), NodeId)\n| summarize Rank", StringComparison.Ordinal));
        Assert.Equal("""{"label":"Said As","text":"button, buttons"}""", pressed!["rows"]![1]!.ToJsonString());
        Assert.Contains(asked, query => query.Contains("| where NodeId in (\"button\", \"buttons\")", StringComparison.Ordinal));
    }

    // Every word starts Bronze. A Silver node takes in the Bronze words it was made from, their count and their edge, and pressed it lists them; the
    // query names the person, so nobody else's Silver is read.
    [Theory]
    [InlineData(0, "Bronze", "[\"button\"]", "Tier=Bronze")]                                              // no Silver yet
    [InlineData(1, "Silver", "[\"button\",\"knob\"]", "Tier=Silver; Made From Bronze=button, knob")]      // one Silver node took in two
    [InlineData(2, "Gold", "[\"knob\"]", "Tier=Gold; Made From Bronze=knob")]                             // Gold, said only by another word
    public async Task ANodeIsDrawnInTheBestTierThatTookItIn(int rank, string tier, string words, string rows)
    {
        var asked = new List<string>();
        var tools = new maas.Functions.OperationalTools(
            (query, _) => Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(query.Contains("Places", StringComparison.Ordinal)
                ? KustoResponse(["Id", "Kind"], ["button", GraphKinds.Noun], ["buttons", GraphKinds.Noun], ["knob", GraphKinds.Noun], ["coat", GraphKinds.Noun])
                : query.Contains("InGold", StringComparison.Ordinal) ? KustoResponse(["Tier", "Words", "Type", "InGold", "Nodes", "Newest"],
                    ["Silver", "buttons", "object", false, 1, "2026-10-10T00:00:00Z"], ["Gold", "button", "idea", false, 1, "2026-10-10T00:00:00Z"]) : KustoResponse([], []))),
            (query, _) =>
            {
                asked.Add(query);
                return Task.FromResult(query.Contains("Turns = tolong(dcount", StringComparison.Ordinal)
                    ? KustoResponse(["name", "Turns", "Occurrences", "First", "Last", "Author", "Rank", "Words"],
                        ["button", 3, 4, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "User", rank, words], ["coat", 1, 1, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "User", 0, "[\"coat\"]"])
                    : query.Contains("RelationshipCount", StringComparison.Ordinal) ? EdgeAggregateResponse(["button", "coat", "on", 2, "2026-10-10T00:00:00Z", true, false, false])
                    : KustoResponse(["TurnId", "Prompt"], ["turn-1", "the knob on my coat"]));
            },
            readPortraits: (_, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["knob"] = "picture" }));

        var drawing = (await tools.GetGraphDrawingAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "u1" }, default))!["snapshot"]!;
        var pressed = await tools.GetGraphSelectionAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "u1", ["node"] = "button" }, default);

        Assert.Equal([$"button:{tier}", "coat:Bronze"], drawing["nodes"]!.AsArray().Select(node => $"{node!["id"]}:{node["tier"]}"));
        // Typed as the tier it is drawn in, a plural's type under its singular.
        Assert.Equal(tier switch { "Silver" => "object", "Gold" => "idea", _ => "" }, drawing["nodes"]![0]!["badge"]!.ToString());
        Assert.Equal(["button>coat"], drawing["links"]!.AsArray().Select(link => $"{link!["source"]}>{link["target"]}"));
        Assert.Equal(new[] { "Bronze", tier }.Distinct(), drawing["metals"]!.AsArray().Select(metal => metal!["tier"]!.ToString()));
        // The side bar names every tier, one that holds nothing yet too, each in its own metal.
        Assert.Equal(TierMetals.All.Select(metal => metal.Tier), drawing["sources"]![0]!["tiers"]!.AsArray().Select(each => each!["name"]!.ToString()));
        Assert.All(TierMetals.All.Zip(drawing["sources"]![0]!["tiers"]!.AsArray()), pair => Assert.Contains(pair.First.Colour, pair.Second!["svg"]!.ToString(), StringComparison.Ordinal));
        Assert.Equal(rank > 0, drawing["portraits"]!["button"] is not null);
        Assert.StartsWith(rows + "; Speaker=", string.Join("; ", pressed!["rows"]!.AsArray().Select(row => $"{row!["label"]}={row["text"]}")), StringComparison.Ordinal);
        Assert.All(asked, query => Assert.Contains("SilverNodes | where UserId in (\"u1\") | summarize arg_max(Made, IsCurrent", query, StringComparison.Ordinal));
        Assert.All(asked, query => Assert.Contains("GoldNodes | where UserId in (\"u1\")", query, StringComparison.Ordinal));
    }

    // Everyone's graph holds no one person's tiers, so its nodes keep the plain look and its queries read none.
    [Fact]
    public async Task EveryonesGraphIsDrawnWithoutTiers()
    {
        var reader = new GraphNodesReader((_, _) => Task.FromResult(KustoResponse(["name", "Turns", "Occurrences", "First", "Last", "Author"], ["dog", 2, 3, "2026-10-10T00:00:00Z", "2026-10-11T00:00:00Z", "User"])));
        var drawn = GraphDrawing.Answer((await reader.ReadSnapshotAsync()).ToGraphSnapshot() with { Kinds = new Dictionary<string, string>() }, "", 1)["snapshot"]!;

        Assert.DoesNotContain("Taken", reader.BuildNodesQuery() + new GraphTrailsReader((_, _) => Task.FromResult(string.Empty)).BuildTrailsQuery(), StringComparison.Ordinal);
        Assert.Equal("", drawn["nodes"]![0]!["tier"]!.ToString());
        Assert.Empty(drawn["metals"]!.AsArray());
        Assert.Empty(drawn["sources"]![0]!["tiers"]!.AsArray());
    }

    // A word excluded, or judged no thing where it was said, is left out by one rule wherever the graph is read: drawn, counted, pressed, listed and recalled by, its edges with it.
    [Fact]
    public void AWordJudgedNoThingLeavesTheDrawing()
    {
        static Task<string> Nothing(string query, CancellationToken token) => Task.FromResult(string.Empty);
        var nodes = new GraphNodesReader(Nothing, userIds: ["u1"]);
        var trails = new GraphTrailsReader(Nothing, userIds: ["u1"]);

        var pressed = new System.Text.Json.Nodes.JsonObject { ["node"] = "fall" };
        var asked = NodeRecall.Asked.Of([new PromptWord("fall", "noun", new System.Text.Json.Nodes.JsonArray(0.1, 0.2), string.Empty)], 0.7);

        Assert.All([nodes.BuildNodesQuery(), new GraphNodesReader(Nothing).BuildNodesQuery(), nodes.BuildNodeTurnsQuery("fall"), GraphKinds.Query("u1"), OperationalAnswer.NodesQuery(pressed)], query => Assert.Contains(NodeJudging.Standing, query, StringComparison.Ordinal));
        Assert.All([NodeJudging.Standing, NodeRecall.MatchedQuery(asked, "u1"), NodeRecall.NearestQuery(asked, "u1")], query => Assert.Contains(NodeJudging.StandingWords, query, StringComparison.Ordinal));
        Assert.All([trails.BuildTrailsQuery(), trails.BuildTrailOccurrencesQuery("fall", "ball"), OperationalAnswer.EdgesQuery(pressed)!],
            query => Assert.Contains(NodeJudging.StandingEdges, query, StringComparison.Ordinal));
        Assert.All([(NodeJudging.Standing, "NodeId"), (NodeJudging.StandingEdges, "SourceId"), (NodeJudging.StandingEdges, "TargetId")], each =>
        {
            Assert.Contains(ExcludedWordsTable.LeaveOut(each.Item2), each.Item1, StringComparison.Ordinal);
            Assert.Contains($"on {each.Item2}, TranscriptId, Theirs", each.Item1, StringComparison.Ordinal);
            Assert.Contains(TurnedDownLines.LeaveOutSaid(each.Item2), each.Item1, StringComparison.Ordinal);
        });
    }

    // The person is still the person where Gold drew their first name under their whole one.
    [Theory]
    [InlineData("alex rivera", "alex rivera")] // drawn under another word
    [InlineData("", "alex")]                   // drawn as itself
    public void ThePersonsNodeStaysThePersonWhateverItIsDrawnAs(string under, string person)
    {
        var read = new Dictionary<string, string> { ["alex"] = GraphKinds.You, ["rex"] = GraphKinds.Name };

        Assert.Equal(GraphKinds.You, GraphKinds.Of(person, GraphKinds.DrawnUnder(under.Length == 0 ? new Dictionary<string, string>() : new Dictionary<string, string> { ["alex"] = under }, read)!));
    }

    // A word's icon is its tier's pastel, ringed and marked in that metal's dark shade; the person's own and what a photo made stay as they were.
    [Theory]
    [InlineData(GraphKinds.Noun, true)]
    [InlineData(GraphKinds.Location, true)]
    [InlineData(GraphKinds.Name, true)]
    [InlineData(GraphKinds.You, false)]
    [InlineData(GraphKinds.Photo, false)]
    public void OnlyAWordIsDrawnOnMetal(string name, bool onMetal)
    {
        var kind = GraphKinds.All.Single(each => each.Name == name);

        Assert.All(TierMetals.All, metal => Assert.Equal(onMetal, kind.SvgOn(metal).Contains(metal.Colour, StringComparison.Ordinal) && kind.SvgOn(metal).Contains($"fill='{metal.Edge}'", StringComparison.Ordinal)));
        Assert.Equal(onMetal, kind.SvgOn(TierMetals.Gold) != kind.Svg);
    }

    private static NodeTypeBadges Typed(params (string Tier, string Node, string Type)[] nodes)
        => NodeTypeBadges.Read(KustoTable.Read(KustoResponse(["Tier", "Words", "Type", "InGold", "Nodes", "Newest"], [.. nodes.Select(node => new object[] { node.Tier, node.Node, node.Type, false, 1, "2026-10-10T00:00:00Z" })])), KnownNodeTypes.BuiltWith);

    private static Photo Picture(string id, string name, string[] people, string[] pets, string place, string storedIn = "Hearth")
        => new(id, DateTimeOffset.UnixEpoch, "u1", name, people, pets, place, "2026-07", PhotosTable.About, "Splashing off the dock", "f", storedIn, "Photos/dock.jpg", 0);

    // Two conversation nodes, the person's own and a pet's, with one photo of both, a stranger and a place never talked about.
    private static GraphSnapshot Pictured(long held = 1)
        => GraphPhotos.Add(GraphSnapshot.FromRead([Node("alex"), Node("rex")], [Edge("edge", "alex", "rex", "walks")], false, DateTimeOffset.UnixEpoch)
                with { NodeOnlyMode = true, TrailMode = true, Kinds = new Dictionary<string, string> { ["alex"] = GraphKinds.You, ["rex"] = GraphKinds.Name } },
            [Picture("photo-1", "Lake Day", ["Alex Rivera", "Sam Example"], ["Rex"], "Test Lake")], held, "Alex Rivera", new Dictionary<string, string>());

    // A photo is a node joined to who is in it and where, a name already drawn joined rather than doubled, the person's full name to their own node.
    [Fact]
    public void APhotoJoinsWhoIsInItAndWhereToTheNodesAlreadyDrawn()
    {
        var drawing = GraphDrawing.Answer(Pictured(), "", 1);
        var nodes = drawing["snapshot"]!["nodes"]!.AsArray();

        Assert.Equal(["alex:You", "rex:Name", "photo-1:Photo", "sam example:PhotoName", "test lake:PhotoLocation"], nodes.Select(node => $"{node!["id"]}:{node["kind"]}"));
        Assert.Equal(["alex>rex walks", "photo-1>alex shows", "photo-1>sam example shows", "photo-1>rex shows", "photo-1>test lake taken at"],
            drawing["snapshot"]!["links"]!.AsArray().Select(link => $"{link!["source"]}>{link["target"]} {link["type"]}"));
        Assert.Equal("Lake Day", nodes[2]!["label"]!.ToString());
        Assert.Equal("""{"Description":"Splashing off the dock","Who":"Alex Rivera, Sam Example and Rex","Place":"Test Lake","Taken":"about 2026-07","Kept":"on Hearth, at Photos/dock.jpg"}""", nodes[2]!["attributes"]!.ToJsonString());
        Assert.Equal(["Conversations:You,Name", "Photos:Photo,PhotoName,PhotoLocation"],
            drawing["snapshot"]!["sources"]!.AsArray().Select(source => $"{source!["name"]}:{string.Join(",", source["kinds"]!.AsArray())}"));
        Assert.StartsWith("5 nodes, 4 edges", drawing["status"]!.ToString());
        Assert.DoesNotContain("Photos:", drawing["status"]!.ToString());
    }

    // A search reaches a photo by any of its words, and from it who is in it; past the most drawn, the status says how many there are.
    [Theory]
    [InlineData("splashing", "its description")]
    [InlineData("sam", "who is in it")]
    [InlineData("about 2026-07", "when it was taken")]
    public void ASearchFindsAPhotoByItsWords(string search, string equivalenceClass)
    {
        var drawing = GraphDrawing.Answer(Pictured(held: 1200), search, 1);

        Assert.True(drawing["filter"]!["matchedIds"]!.AsArray().Any(id => id!.ToString() == "photo-1"), equivalenceClass);
        Assert.EndsWith(" | Photos: newest 1 of 1,200", drawing["status"]!.ToString());
    }

    // What a photo made is answered from the photo, and a node a conversation made lists the photos it is in under its own details.
    [Fact]
    public void APressedPhotoOrNameSaysWhatThePhotosKnow()
    {
        var drawn = Pictured();
        string Said(GraphNodeDetail? detail) => detail is null ? "" : detail.Title + ": " + string.Join("; ", detail.Rows.Select(row => $"{row.Label}={row.Text}"));

        Assert.StartsWith("Lake Day: Description=Splashing off the dock", Said(GraphPhotos.Detail(drawn, "photo-1", "")));
        Assert.Equal("test lake: =Photos; Taken here=Lake Day", Said(GraphPhotos.Detail(drawn, "test lake", "")));
        Assert.Equal("Lake Day -> rex: Photo=Lake Day; Shows=rex", Said(GraphPhotos.Detail(drawn, "", GraphTrailIdentity.ForPair("photo-1", "rex"))));
        Assert.Null(GraphPhotos.Detail(drawn, "rex", ""));
        Assert.Null(GraphPhotos.Detail(drawn, "", "edge"));
        Assert.Equal(["Photos", "Lake Day"], GraphPhotos.Showing(drawn, "rex").Select(row => row.Text));
    }

    // The drawing reads the asking person's photos alone, draws them where no conversation made a node yet, and is as it was where there are none
    // or they could not be read.
    [Theory]
    [InlineData("photos", 2, "a graph of photos alone")]
    [InlineData("none", 0, "no photos")]
    [InlineData("failed", 0, "photos that could not be read")]
    public async Task TheDrawingReadsThePersonsOwnPhotos(string held, int expected, string equivalenceClass)
    {
        string asked = string.Empty;
        var tools = new maas.Functions.OperationalTools(
            (query, _) =>
            {
                if (!query.Contains("| summarize arg_max(SavedAt", StringComparison.Ordinal))
                    return Task.FromResult<IReadOnlyList<KustoRow>>([]);
                asked = query;
                return held == "failed" ? throw new TimeoutException("slow") : Task.FromResult<IReadOnlyList<KustoRow>>(KustoTable.Read(held == "none" ? KustoResponse([], [])
                    : KustoResponse(["PhotoId", "SavedAt", "Name", "Pets", "StoredIn", "StoredAt", "Held"], ["photo-1", "2026-10-10T00:00:00Z", "Lake Day", "[\"Rex\"]", "Hearth", "dock.jpg", 1])));
            },
            (query, _) => Task.FromResult(query.Contains("RelationshipCount", StringComparison.Ordinal) ? EdgeAggregateResponse()
                : KustoResponse(["name", "Turns", "Occurrences", "First", "Last", "Author"])));

        var drawing = await tools.GetGraphDrawingAsync(new System.Text.Json.Nodes.JsonObject { ["userId"] = "u\"1" }, default);

        Assert.True(expected == drawing!["snapshot"]!["nodes"]!.AsArray().Count, equivalenceClass);
        Assert.Equal(expected == 0, drawing["overlay"] is not null);
        Assert.Contains("where UserId == \"u\\\"1\"", asked);
    }

    private enum BrowserRender { MissingEndpoint, HideEve, Error, HideNames, Photo, Tiers, HideSilver }

    // One headless browser renders them all, because starting it is most of each render's time; the first test to ask starts it.
    private static readonly Lazy<Task<JsonElement[]>> BrowserRenders = new(RenderAllInBrowserAsync);

    private static async Task<JsonElement> RenderedInBrowserAsync(BrowserRender render)
        => (await BrowserRenders.Value)[(int)render];

    private static async Task<JsonElement[]> RenderAllInBrowserAsync()
    {
        var dogVisitsPark = GraphSnapshot.FromRead(
            [Node("dog") with { Authorship = new GraphRowAuthorship("User"), Turns = 2 }],
            [Edge("edge", "dog", "park", "visits") with { Authorship = new GraphRowAuthorship("Eve"), Weight = 2 }],
            false, DateTimeOffset.UnixEpoch) with { NodeOnlyMode = true, TrailMode = true, Relationships = 2, Kinds = new Dictionary<string, string>(),
                Portraits = GraphPortraits.Pictures([("park", PhotosTests.Drawn)]) };
        var dogAlone = GraphSnapshot.FromRead(
            [Node("dog") with { Authorship = new GraphRowAuthorship("User") }], [], false, DateTimeOffset.UnixEpoch)
            with { NodeOnlyMode = true, TrailMode = true };

        var dogAndRex = GraphSnapshot.FromRead(
            [Node("dog"), Node("rex")], [Edge("edge", "dog", "rex", "called")], false, DateTimeOffset.UnixEpoch)
            with { NodeOnlyMode = true, TrailMode = true, Kinds = new Dictionary<string, string> { ["rex"] = GraphKinds.Name } };

        var tiers = GraphSnapshot.FromRead([.. TierMetals.All.Select(metal => Node(metal.Tier.ToLowerInvariant()) with { Tier = metal.Tier })], [], false, DateTimeOffset.UnixEpoch)
            with { NodeOnlyMode = true, TrailMode = true, Kinds = new Dictionary<string, string>(), Types = Typed(("Silver", "silver", "person"), ("Gold", "gold", "person")) };

        // In BrowserRender's order, since each test reads its result by that position.
        (GraphSnapshot Snapshot, string Mode)[] jobs = [(dogVisitsPark, "snapshot"), (dogVisitsPark, "hide-eve"), (dogAlone, "error"), (dogAndRex, "off-Name"), (Pictured(), "snapshot"), (tiers, "snapshot"), (tiers, "off-Silver")];

        var payloadPaths = new List<string>();
        var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(RepositoryFolder.FindUpward("eve.slnx")!, "eve-tests", "GraphBrowser.cjs"));
        start.ArgumentList.Add(Path.Combine(RepositoryFolder.FindUpward("eve.slnx")!, "eve-interface", "Assets", "Graph", "index.html"));
        foreach (var (snapshot, mode) in jobs)
        {
            string payloadPath = Path.Combine(Path.GetTempPath(), "eve-graph-payload-" + Guid.NewGuid().ToString("N") + ".json");
            await File.WriteAllTextAsync(payloadPath, GraphSnapshotJson.Serialize(snapshot));
            payloadPaths.Add(payloadPath);
            start.ArgumentList.Add(payloadPath);
            start.ArgumentList.Add(mode);
        }

        using var process = new Process { StartInfo = start };
        bool started = false;
        try
        {
            started = process.Start();
            Assert.True(started);
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, await error);
            using var results = JsonDocument.Parse(await output);
            return results.RootElement.EnumerateArray().Select(result => result.Clone()).ToArray();
        }
        finally
        {
            if (started && !process.HasExited) process.Kill(entireProcessTree: true);
            foreach (string payloadPath in payloadPaths)
                File.Delete(payloadPath);
        }
    }
}

// Where a remembered turn came from: Nodes and Edges reach it by TranscriptId, and the Graph detail names a test's trial under each turn.
public sealed class MemoryOriginTests
{
    private static readonly MemoryOrigin TestTurn = new("turn-1", "automated", "eve", "tr-1a2b", "tc-dog-name-session-break", 1, 1, 1);

    // A memory's origin line says who said it and, for a trial, which test and attempt, so a memory from a test is never taken for the person's.
    [Theory]
    [InlineData("test", "from evaluation tc-dog-name-session-break v1 trial tr-1a2b step 1, said by eve")] // a test's turn names its case, version, trial and step
    [InlineData("retried test", "from evaluation tc-dog-name-session-break v1 trial tr-1a2b step 1 attempt 2, said by eve")] // a second attempt says so
    [InlineData("desktop", "from windows, said by Alex")] // a person's turn names the channel and the person
    public void AnOriginLineSaysWhoSaidItAndWhichTest(string origin, string line)
    {
        var value = origin switch
        {
            "test" => TestTurn,
            "retried test" => TestTurn with { Attempt = 2 },
            _ => new MemoryOrigin("turn-2", "windows", "Alex", string.Empty, string.Empty, 0, 0, 0)
        };

        Assert.Equal(line, value.Line());
    }

    // A node's origin joins the turns that put it in Nodes to their Transcripts rows and reads the Payload's channel, speaker and test.
    [Theory]
    [InlineData("node", "| where NodeId in (\"moose\")")] // a node is found by its id
    [InlineData("edge", "| where SourceId in (\"dog\") and TargetId in (\"moose\")")] // an edge by its two ends
    public void TheOriginReaderJoinsTheTurnsThatPlantedIt(string kind, string predicate)
    {
        string query = kind == "node" ? MemoryOriginReader.ForNodeQuery(["moose"]) : MemoryOriginReader.ForEdgeQuery(["dog"], ["moose"]);

        Assert.Contains(predicate, query);
        Assert.Contains("| distinct TurnId = TranscriptId;", query);
        Assert.Contains("| where Role == \"Exchange\" and TranscriptId in (turnIds)", query);
        Assert.Contains("UserDisplayName = tostring(Payload.UserDisplayName)", query);
        Assert.Contains("TrialId = tostring(Payload.Test.TrialId)", query);
        Assert.Contains("EvaluationStepNumber = toint(Payload.Test.StepNumber)", query);
    }

    // The Graph detail gains an Origin row under each TurnId whose origin was read, and nothing under one that was not.
    [Fact]
    public void TheGraphDetailShowsEachTurnsOriginUnderIt()
    {
        var detail = new GraphNodeDetail("moose",
        [
            new GraphNodeDetailRow("TranscriptId", "turn-1"),
            new GraphNodeDetailRow("Prompt", "My dog's name is Rex."),
            new GraphNodeDetailRow("TranscriptId", "turn-9"),
            new GraphNodeDetailRow("Prompt", "Rex again")
        ]);

        var shown = MemoryOriginReader.WithOrigins(detail, [TestTurn]);

        Assert.Equal(
            new[] { "TranscriptId: turn-1", "Origin: from evaluation tc-dog-name-session-break v1 trial tr-1a2b step 1, said by eve", "Prompt: My dog's name is Rex.", "TranscriptId: turn-9", "Prompt: Rex again" },
            shown.Rows.Select(row => $"{row.Label}: {row.Text}").ToArray());
    }
}

// Guards authorship from the node read paths through to the colour on the screen.
// See decision-authorship-is-projected-on-read.
public sealed class GraphAuthorColourTests
{
    // Order is the definition: a backfilled row also reads Author=user, so testing author before origin would draw an unwitnessed graph as witnessed.
    [Fact]
    public void BackfillIsDecidedBeforeAuthor()
    {
        Assert.Equal(
            GraphAuthorPalette.BackfillBucket,
            GraphAuthorPalette.BucketFor("user", "backfill"));

        Assert.Equal(
            GraphAuthorPalette.BackfillBucket,
            GraphAuthorPalette.BucketFor("assistant", "backfill"));
    }

    // Refusing to guess is not the same as guessing "user". This is the laundering the field exists
    // to prevent, and a palette is a very quiet place for it to happen.
    [Theory]
    [InlineData("   ")] // No author recorded; whitespace rather than empty, so a trim-free emptiness check fails it
    public void AnUnrecordedAuthorIsNeverDrawnAsThePerson(string author)
    {
        string bucket = GraphAuthorPalette.BucketFor(author, "observed");

        Assert.Equal(GraphAuthorPalette.UnknownBucket, bucket);
        Assert.NotEqual(GraphAuthorPalette.UserBucket, bucket);
    }

    // Every bucket distinctly coloured, derived from the array rather than from a written-down list,
    // so a fifth bucket sharing a colour with a fourth fails here instead of on screen.
    [Fact]
    public void NoTwoBucketsShareAColour()
    {
        var colours = GraphAuthorPalette.Swatches.Select(swatch => swatch.Color).ToList();

        Assert.Equal(colours.Count, colours.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    // The wire contract: both halves of the drift guard depend on the payload carrying the swatches and a bucket per row.
    [Fact]
    public void TheSnapshotPayloadCarriesTheLegendAndABucketPerRow()
    {
        var node = new GraphSnapshotNode(
            "n1", "Frank Capra", "Entity", "frank-capra", "Candidate", 0.9, 1,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(),
            new GraphRowAuthorship("assistant", "answer", "assistant", "observed"));

        var edge = new GraphSnapshotEdge(
            "e1", "n1", "n2", "directed", "Candidate", 0.9, 1, DateTimeOffset.UnixEpoch,
            new Dictionary<string, string>(),
            new GraphRowAuthorship("user", "prompt", "user", "backfill"));

        string json = GraphSnapshotJson.Serialize(GraphSnapshot.FromRead([node], [edge], false, DateTimeOffset.UnixEpoch));

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var legend = root.GetProperty("authorLegend");
        Assert.Equal(GraphAuthorPalette.Swatches.Count, legend.GetArrayLength());

        foreach (var swatch in GraphAuthorPalette.Swatches)
        {
            Assert.Contains(legend.EnumerateArray(), entry =>
                entry.GetProperty("bucket").GetString() == swatch.Bucket &&
                entry.GetProperty("color").GetString() == swatch.Color &&
                entry.GetProperty("meaning").GetString() == swatch.Meaning);
        }

        Assert.Equal(
            GraphAuthorPalette.AssistantBucket,
            root.GetProperty("nodes")[0].GetProperty("author").GetString());

        // Backfill on the edge, even though its author reads `user`. This is the ordering rule
        // arriving all the way at the wire rather than only at BucketFor.
        Assert.Equal(
            GraphAuthorPalette.BackfillBucket,
            root.GetProperty("links")[0].GetProperty("author").GetString());
    }
}
