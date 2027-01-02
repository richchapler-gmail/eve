using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// MCP tools: get_transcripts, the turns recorded for the person asking, a page at a time, and get_transcript_turn, one of them whole as the
// Transcripts page draws it; get_turn_averages, what an average one goes through; get_chunks, the chunks recall reads with their tiers, rechunk_chunks, Silver made now; get_cache, the texts
// the embedding cache holds; compare_chunking_models, recent turns chunked again by each model worth comparing; get_graph, the graph's nodes most named first; get_graph_drawing and get_graph_selection, the drawn graph.
public sealed class OperationalTools
{
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> _query;
    private readonly Func<string, CancellationToken, Task<string>> _text;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<CancellationToken, Task<JsonNode?>> _readNightly;
    // Each takes the model first, then the instruction and the prompt.
    private readonly Func<string, string, string, CancellationToken, Task<(string Text, string Error)>> _distill;
    private readonly Func<string, string, string, CancellationToken, Task<(string Text, string Error)>> _rechunk;
    // The model a job is chosen to run on, asked once a run, so the rows it writes name the model that made them.
    private readonly Func<ModelJob, CancellationToken, Task<string>> _modelFor;
    private readonly Func<Task<string?>> _clusterState;
    private readonly EmbedTexts _embed;
    private readonly Func<string, CancellationToken, Task<IReadOnlyDictionary<string, string>>> _readPortraits;
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task> _sendRecords;
    // Sends records in one batch or not at all; false when one batch can't hold them.
    private readonly Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>> _sendWhole;
    private readonly SilverTools? _silver;
    // The prompts in force, so a comparison asks what a live turn is asked.
    private readonly Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>> _prompts;
    private readonly Func<CancellationToken, Task<ModelPrompt>> _judgePrompt;
    // Whether the graph is drawn from what the Bronze Node prompt named.
    private readonly Func<CancellationToken, Task<bool>> _byPrompt;
    private readonly Func<CancellationToken, Task<KnownNodeTypes>> _types;
    // The field a failed Re-Chunk names its reason in.
    private const string RechunkFailure = "failure";
    private readonly Func<string, string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> _compare;

    private readonly Func<string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>> _judgeNodes;


    private readonly Func<CancellationToken, Task<(IReadOnlyList<JobRun> Runs, string? Error)>> _readRuns;

    public OperationalTools(Func<string, CancellationToken, Task<IReadOnlyList<KustoRow>>> query, Func<string, CancellationToken, Task<string>>? text = null,
        Func<DateTimeOffset>? now = null, Func<CancellationToken, Task<JsonNode?>>? readNightly = null,
        Func<string, string, string, CancellationToken, Task<(string Text, string Error)>>? distill = null, Func<IReadOnlyList<byte[]>, CancellationToken, Task>? sendRecords = null,
        Func<string, string, string, CancellationToken, Task<(string Text, string Error)>>? rechunk = null,
        Func<string, string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>>? compare = null,
        Func<ModelJob, CancellationToken, Task<string>>? modelFor = null, Func<Task<string?>>? clusterState = null, EmbedTexts? embed = null,
        Func<string, CancellationToken, Task<IReadOnlyDictionary<string, string>>>? readPortraits = null,
        Func<CancellationToken, Task<(IReadOnlyList<JobRun> Runs, string? Error)>>? readRuns = null,
        Func<string, string, string, CancellationToken, Task<(string Text, string Error, long InputTokens, long OutputTokens)>>? judgeNodes = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task<bool>>? sendWhole = null, SilverTools? silver = null, Func<CancellationToken, Task<IReadOnlyList<PromptTable.Version>>>? prompts = null,
        Func<CancellationToken, Task<ModelPrompt>>? judgePrompt = null,
        Func<CancellationToken, Task<bool>>? byPrompt = null, Func<CancellationToken, Task<KnownNodeTypes>>? types = null)
    {
        _types = types ?? (static _ => Task.FromResult(KnownNodeTypes.BuiltWith));
        _byPrompt = byPrompt ?? (static _ => Task.FromResult(false));
        _prompts = prompts ?? (static _ => Task.FromResult<IReadOnlyList<PromptTable.Version>>([]));
        _judgePrompt = judgePrompt ?? (static _ => Task.FromResult(NodeJudging.Instruction));
        _silver = silver;
        _judgeNodes = judgeNodes ?? ((_, _, _, _) => Task.FromResult((string.Empty, "no model is known to the function app", 0L, 0L)));
        _readRuns = readRuns ?? (static _ => Task.FromResult<(IReadOnlyList<JobRun>, string?)>(([], null)));
        _embed = embed ?? ((texts, _) => Task.FromResult<IReadOnlyList<TextEmbedding>>(texts.Select(_ => new TextEmbedding(null, "no embedding model is known to the function app")).ToList()));
        _readPortraits = readPortraits ?? ((_, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>()));
        _clusterState = clusterState ?? (static () => Task.FromResult<string?>(null));
        _modelFor = modelFor ?? ((_, _) => Task.FromResult(EvaluationTools.EmbeddedCatalog().RestateModel));
        _compare = compare ?? ((_, _, _, _, _) => Task.FromResult((string.Empty, "no model is known to the function app", 0L, 0L)));
        _rechunk = rechunk ?? ((_, _, _, _) => Task.FromResult((string.Empty, "no model is known to the function app")));
        _distill = distill ?? ((_, _, _, _) => Task.FromResult((string.Empty, "no model is known to the function app")));
        _sendRecords = sendRecords ?? ((_, _) => Task.CompletedTask);
        _sendWhole = sendWhole ?? ((_, _) => Task.FromResult(true));
        _readNightly = readNightly ?? (_ => Task.FromResult<JsonNode?>(new JsonObject { ["message"] = "no factory is known to the function app" }));
        _query = query ?? throw new ArgumentNullException(nameof(query));
        _text = text ?? ((_, _) => Task.FromResult("{}"));
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    private static string? Person(JsonObject body)
        => body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id) ? id : null;

    // One of the person asking's turns, the newest first by page, whole as the desktop's Transcripts page drew it.
    public async Task<JsonNode?> GetTranscriptTurnAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no transcripts are read." };
        int page = OperationalAnswer.Page(body);
        var instructions = InstructionsEverAsync(cancellationToken);
        string raw = await _text(TranscriptPageQuery.Build(EveTables.Transcripts, page, 1, OperationalAnswer.Search(body), null, [userId]), cancellationToken).ConfigureAwait(false);
        var exchanges = TranscriptStore.ParseExchanges(raw);
        var shown = exchanges.Take(1).ToArray();
        bool made = body[TurnMade.Asked] is JsonValue asked && asked.TryGetValue(out bool wanted) && wanted;
        var averages = made ? AverageTimesAsync(userId, cancellationToken) : Task.FromResult<JsonObject?>(null);
        var types = made && shown.Length > 0 ? ReadTypesAsync(userId, cancellationToken) : Task.FromResult<Func<IReadOnlyDictionary<string, string>?, NodeTypeBadges>>(static _ => NodeTypeBadges.None);
        var (became, steps) = made && shown.Length > 0 ? await MadeOfAsync(userId, shown[0].TurnId, types, cancellationToken).ConfigureAwait(false) : (null, null);
        return new JsonObject
        {
            ["turn"] = shown.Length == 0 ? null : TranscriptTurnView.Of(shown[0], _now(), TranscriptExchange.UsualSummarizing(shown), await instructions.ConfigureAwait(false), became, steps, (await types.ConfigureAwait(false))(null)),
            [BoxTimes.AverageField] = await averages.ConfigureAwait(false),
            ["page"] = page,
            ["more"] = exchanges.Count > 1
        };
    }

    // MCP tool: get_turn_averages, what an average turn of the person asking goes through, step by step, and how each number has moved.
    public async Task<JsonNode?> GetTurnAveragesAsync(JsonObject body, CancellationToken cancellationToken)
        => Person(body) is { } userId ? TurnAverages.Of(await _query(TurnAverages.Query(userId, _now(), JsonKinds.StringOrNull(body["timeZone"])), cancellationToken).ConfigureAwait(false))
            : new JsonObject { ["message"] = "No person was named, so no turns are read." };

    // What the turn became, and what each prompt did on the way; a read that fails leaves the turn drawn without it, and says so.
    private async Task<(JsonObject? Made, IReadOnlyList<PromptSteps.Step>? Steps)> MadeOfAsync(string userId, string turnId, Task<Func<IReadOnlyDictionary<string, string>?, NodeTypeBadges>> types, CancellationToken cancellationToken)
    {
        if (turnId.Length == 0)
            return (null, null);
        try
        {
            var memories = _query(TurnMade.MemoriesQuery(userId, turnId), cancellationToken);
            var steps = StepsOfAsync(userId, turnId, cancellationToken);
            var turnedDown = _query(TurnedDownLines.OfTurnQuery(userId, turnId), cancellationToken);
            var silver = (await _query(NodeMaking.SilverQuery(userId, [], [turnId], []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Silver).ToList();
            var gold = silver.Count == 0 ? [] : (await _query(NodeMaking.GoldQuery(userId, [], silver.Select(node => node.SilverNodeId).ToList(), []), cancellationToken).ConfigureAwait(false)).Select(NodeMaking.Gold).ToList();
            var standing = await steps.ConfigureAwait(false) is { } kept ? PromptSteps.Standing(kept) : null;
            return (TurnMade.Of(await memories.ConfigureAwait(false), silver, gold, standing, turnId, await turnedDown.ConfigureAwait(false), (await types.ConfigureAwait(false))(null)), standing);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (TurnMade.Unread(exception), null);
        }
    }

    // The averages are worth less than the turn, so a read that fails leaves the drawing with the turn's own times.
    private async Task<JsonObject?> AverageTimesAsync(string userId, CancellationToken cancellationToken)
    {
        try
        {
            return BoxTimes.Averages(await _query(BoxTimes.AverageQuery(userId), cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            AnswerInvoke.FailureLog?.Error($"A turn was drawn without the average times, which could not be read: {ExceptionText.Of(exception)}", LogTypes.Function);
            return null;
        }
    }

    // What each prompt did is worth less than what came of it, so a read that fails leaves the rest standing.
    private async Task<IReadOnlyList<PromptSteps.Step>?> StepsOfAsync(string userId, string turnId, CancellationToken cancellationToken)
    {
        try
        {
            return (await _query(PromptSteps.Query(userId, turnId), cancellationToken).ConfigureAwait(false)).Select(PromptSteps.Read).ToList();
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            AnswerInvoke.FailureLog?.Error($"A turn was drawn without what each prompt did, which could not be read: {ExceptionText.Of(exception)}", LogTypes.Function);
            return null;
        }
    }

    // Whom an instruction was for is worth a pill and never a turn, so a read that fails leaves the pills off.
    private async Task<IReadOnlyList<Instruction>?> InstructionsEverAsync(CancellationToken cancellationToken)
    {
        try
        {
            return InstructionTable.Read(await _query(InstructionTable.EveryVersionQuery, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // The person asking's graph, as the desktop drew the person it acted as.
    public async Task<JsonNode?> GetGraphDrawingAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no graph is read." };
        var portraits = ReadPortraitsAsync(userId, cancellationToken);
        var photos = ReadPhotosAsync(userId, cancellationToken);
        var types = ReadTypesAsync(userId, cancellationToken);
        var (kinds, person) = await ReadKindsAsync(userId, cancellationToken).ConfigureAwait(false);
        var joined = PluralForms.Joined(kinds);
        var (nodes, trails) = await ReadGraphAsync(userId, joined, cancellationToken).ConfigureAwait(false);
        var (newest, held) = await photos.ConfigureAwait(false);
        var under = nodes.DrawnUnder();
        var snapshot = GraphPhotos.Add(nodes.ToGraphSnapshot(trails) with { Kinds = GraphKinds.DrawnUnder(under, kinds), Types = (await types.ConfigureAwait(false))(joined), Portraits = GraphPortraits.Under(under, await portraits.ConfigureAwait(false)) }, newest, held, person, under);
        return GraphDrawing.Answer(snapshot, GraphDrawing.Text(body, "search"), GraphDrawing.Hops(body));
    }

    // The graph is worth drawing without its icons, so kinds that could not be read leave it as it was. The person's name goes with them.
    private async Task<(IReadOnlyDictionary<string, string>? Kinds, string? Person)> ReadKindsAsync(string userId, CancellationToken cancellationToken)
    {
        var name = ReadPersonNameAsync(userId, cancellationToken);
        try
        {
            var read = GraphKinds.Read(await _query(GraphKinds.Query(userId, await BronzeAsync(userId, cancellationToken).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false));
            string? person = await name.ConfigureAwait(false);
            return (GraphKinds.WithPerson(read, person), person);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException) { return (null, await name.ConfigureAwait(false)); }
    }

    // What each Silver and Gold node is, told once the plurals drawn under their singulars are known; unread, each wears its kind's word.
    private async Task<Func<IReadOnlyDictionary<string, string>?, NodeTypeBadges>> ReadTypesAsync(string userId, CancellationToken cancellationToken)
    {
        var known = _types(cancellationToken);
        IReadOnlyList<KustoRow> rows = [];
        try { rows = await _query(NodeTypeBadges.Query(userId), cancellationToken).ConfigureAwait(false); }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            AnswerInvoke.FailureLog?.Error($"Nodes were drawn without their types, which could not be read: {ExceptionText.Of(exception)}", LogTypes.Function);
        }
        var types = await known.ConfigureAwait(false);
        return joined => NodeTypeBadges.Read(rows, types, joined);
    }

    // The person's own newest photos and how many they hold; unread, the graph is drawn without them.
    private async Task<(IReadOnlyList<Photo> Newest, long Held)> ReadPhotosAsync(string userId, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await _query(PhotosTable.DrawnQuery(userId), cancellationToken).ConfigureAwait(false);
            var newest = rows.Select(PhotosTable.Read).OfType<Photo>().ToArray();
            return (newest, rows.Count > 0 && long.TryParse(rows[0].Text("Held"), out long held) ? held : newest.Length);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException)
        {
            AnswerInvoke.FailureLog?.Error($"The graph was drawn without its photos, which could not be read: {exception.Message}", LogTypes.Function);
            return ([], 0);
        }
    }

    // What the person is called, for the node that is them; unread, no node is.
    private async Task<string?> ReadPersonNameAsync(string userId, CancellationToken cancellationToken)
    {
        try { return (await _query(TurnSummary.PersonNameQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Name")).FirstOrDefault(); }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException) { return null; }
    }

    // As with its icons, the graph is worth drawing without its pictures; the failure is on Logs as a storage error.
    private async Task<IReadOnlyDictionary<string, string>?> ReadPortraitsAsync(string userId, CancellationToken cancellationToken)
    {
        try { return await _readPortraits(userId, cancellationToken).ConfigureAwait(false); }
        catch (global::Azure.RequestFailedException exception)
        {
            AnswerInvoke.FailureLog?.Error($"The graph was drawn without its pictures, which could not be read: {exception.Message}", LogTypes.Function);
            return null;
        }
    }

    // A node or an edge pressed on the drawn graph: what the desktop's side bar said of it, the turns behind it and where each came from.
    public async Task<JsonNode?> GetGraphSelectionAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no graph is read." };
        string node = GraphDrawing.Text(body, "node"), edge = GraphDrawing.Text(body, "edge");
        var photos = ReadPhotosAsync(userId, cancellationToken);
        var (kinds, person) = await ReadKindsAsync(userId, cancellationToken).ConfigureAwait(false);
        var joined = PluralForms.Joined(kinds);
        var bronze = await BronzeAsync(userId, cancellationToken).ConfigureAwait(false);
        var (nodes, trails) = await ReadGraphAsync(userId, joined, cancellationToken).ConfigureAwait(false);
        var snapshot = nodes.ToGraphSnapshot(trails);
        var (newest, held) = await photos.ConfigureAwait(false);
        var under = nodes.DrawnUnder();
        var drawn = GraphPhotos.Add(snapshot with { Kinds = GraphKinds.DrawnUnder(under, kinds) }, newest, held, person, under);
        // What a photo made, a node or a line from one, has no turns behind it, so it is answered from the photos alone.
        if (GraphPhotos.Detail(drawn, node, edge) is { } pictured)
            return GraphDrawing.Detail(pictured);
        if (node.Length > 0)
        {
            var summary = nodes.Nodes.FirstOrDefault(candidate => string.Equals(candidate.Name, node, StringComparison.Ordinal));
            if (summary is null && snapshot.Nodes.FirstOrDefault(candidate => candidate.Id == node) is { } endpoint)
                summary = new GraphNodeSummary(endpoint.Id, endpoint.Turns, endpoint.Occurrences, endpoint.FirstSeen, endpoint.LastSeen, endpoint.Provenance.Author) { Tier = endpoint.Tier };
            if (summary is null)
                return new JsonObject { ["message"] = "That node is no longer in the last snapshot. Refresh to read again." };
            var turns = await new GraphNodesReader(_text, nodesTable: bronze.Nodes(), userIds: [userId], joined: joined).ReadNodeTurnsAsync(summary.Name, nodes.WordsOf(summary.Name), cancellationToken).ConfigureAwait(false);
            var detail = GraphNodeDetails.ForNode(summary, turns, GraphDrawing.Time, snapshot.Edges);
            detail = await WithOriginsAsync(detail, MemoryOriginReader.ForNodeQuery(nodes.WordsOf(summary.Name), bronze.Nodes()), cancellationToken).ConfigureAwait(false);
            return GraphDrawing.Detail(detail with { Rows = [.. detail.Rows, .. GraphPhotos.Showing(drawn, summary.Name)] });
        }
        if (snapshot.Edges.FirstOrDefault(candidate => string.Equals(candidate.Id, edge, StringComparison.Ordinal)) is not { } found)
            return new JsonObject { ["message"] = "That edge is no longer in the last snapshot. Refresh to read again." };
        var (sourceWords, targetWords) = (nodes.WordsOf(found.SourceNodeId), nodes.WordsOf(found.TargetNodeId));
        var occurrences = await new GraphTrailsReader(_text, bronze.Edges(), EveTables.Transcripts, [userId], joined)
            .ReadTrailOccurrencesAsync(found.SourceNodeId, found.TargetNodeId, sourceWords, targetWords, cancellationToken).ConfigureAwait(false);
        var authors = string.Equals(found.Provenance.Author, GraphNodeAuthors.Both, StringComparison.Ordinal)
            ? new[] { GraphNodeAuthors.User, GraphNodeAuthors.Eve }
            : new[] { GraphNodeAuthors.Normalize(found.Provenance.Author) };
        var trail = new GraphTrailSummary(found.SourceNodeId, found.TargetNodeId, found.EdgeType, found.Weight, authors, [], found.LastSeen);
        return GraphDrawing.Detail(await WithOriginsAsync(GraphTrailDetails.ForTrail(trail, occurrences),
            MemoryOriginReader.ForEdgeQuery(sourceWords, targetWords, bronze.Edges()), cancellationToken).ConfigureAwait(false));
    }

    private async Task<BronzeRows> BronzeAsync(string userId, CancellationToken cancellationToken) => new(await _byPrompt(cancellationToken).ConfigureAwait(false), userId);

    private async Task<(GraphNodesSnapshot Nodes, GraphEdgesSnapshot Trails)> ReadGraphAsync(string userId, IReadOnlyDictionary<string, string> joined, CancellationToken cancellationToken)
    {
        var bronze = await BronzeAsync(userId, cancellationToken).ConfigureAwait(false);
        var nodes = new GraphNodesReader(_text, nodesTable: bronze.Nodes(), userIds: [userId], joined: joined).ReadSnapshotAsync(cancellationToken);
        var trails = new GraphTrailsReader(_text, bronze.Edges(), EveTables.Transcripts, [userId], joined).ReadSnapshotAsync(cancellationToken);
        return (await nodes.ConfigureAwait(false), await trails.ConfigureAwait(false));
    }

    // Each turn's origin under its TurnId, so a memory a test planted names the run that planted it; an origin not read leaves the detail as it was.
    private async Task<GraphNodeDetail> WithOriginsAsync(GraphNodeDetail detail, string query, CancellationToken cancellationToken)
    {
        try { return MemoryOriginReader.WithOrigins(detail, MemoryOriginReader.Read(await _query(query, cancellationToken).ConfigureAwait(false))); }
        catch (InvalidOperationException) { return detail; }
    }

    // MCP tool: what eve does on a schedule without being asked, each scheduled pipeline's latest run with its steps and its next run.
    public Task<JsonNode?> GetNightlyAsync(JsonObject body, CancellationToken cancellationToken) => _readNightly(cancellationToken);

    // MCP tool: the person asking's Silver about one subject, the one asked or their most rechunked one with no Gold yet, handed to the job's model, and each
    // atomic fact two or more Bronze chunks in two or more turns support appended to GoldChunks through the Event Hub; Gold is made from Silver only.
    public async Task<JsonNode?> DistillChunksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no chunks are read." };
        string subject = GraphDrawing.Text(body, ChunkDistilling.SubjectField).Trim();
        if (subject.Length == 0)
            subject = (await _query(ChunkDistilling.PickQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Subject")).FirstOrDefault() ?? string.Empty;
        if (subject.Length == 0)
            return new JsonObject { ["message"] = "Every subject's Gold is as new as its Silver, so nothing was distilled." };

        var statements = (await _query(ChunkDistilling.SilverQuery(userId, subject), cancellationToken).ConfigureAwait(false))
            .Select(row => ChunkDistilling.Statement.FromSilver(row.Text("SilverId") ?? string.Empty, row.Text("Kind") ?? string.Empty, row.Text("Chunk") ?? string.Empty,
                (row.Time("ValidFrom") ?? DateTimeOffset.MinValue).UtcDateTime, row.Strings("BronzeKeys"), row.Strings("TranscriptIds")))
            .ToList();
        bool hasSilver = statements.Count > 0;
        string model = await _modelFor(JobModels.Distill, cancellationToken).ConfigureAwait(false);
        statements = ChunkDistilling.AboutTheSubject(statements, subject).ToList();
        if (statements.Sum(statement => statement.BronzeKeys.Count) < ChunkDistilling.FewestBehind)
        {
            if (hasSilver)
                await MarkDistilledAsync(userId, subject, statements, model, cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["subject"] = subject, ["read"] = statements.Count, ["message"] = $"Fewer than {ChunkDistilling.FewestBehind} Bronze chunks stand behind {subject}'s Silver, so nothing was distilled; rechunk_chunks with subject {subject} makes its Silver." };
        }

        var (text, error) = await _distill(model, ChunkDistilling.Instruction, ChunkDistilling.Prompt(subject, statements), cancellationToken).ConfigureAwait(false);
        if (error.Length > 0)
            return new JsonObject { ["subject"] = subject, ["read"] = statements.Count, ["message"] = "Distilling failed: " + error };

        var distillates = ChunkDistilling.Parse(text);
        var golds = ChunkDistilling.Distill(userId, subject, statements, distillates, _now().UtcDateTime, model);
        if (golds.Count > 0)
            await _sendRecords(golds.Select(gold => SendEvent.Encode(gold.Row, SendEvent.GoldChunkKind)).ToList(), cancellationToken).ConfigureAwait(false);
        else
            await MarkDistilledAsync(userId, subject, statements, model, cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["subject"] = subject,
            ["read"] = statements.Count,
            ["gold"] = new JsonArray(golds.Select(gold => (JsonNode)new JsonObject
            {
                ["chunk"] = gold.Row.Chunk,
                ["kind"] = ChunkKinds.Shown(gold.Row.Kind),
                ["count"] = gold.Row.Count,
                ["silver"] = new JsonArray(gold.Silver.Select(statement => (JsonNode)JsonValue.Create(statement.Chunk)!).ToArray()),
                ["bronze"] = new JsonArray(gold.Row.ChunkKeys.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray())
            }).ToArray()),
            ["quarantined"] = new JsonArray(ChunkDistilling.LeftOut(distillates, subject, statements).Select(left => (JsonNode)new JsonObject { ["chunk"] = left.Fact, ["reason"] = left.Reason }).ToArray())
        };
    }

    // MCP tool: the person asking's words on the graph that may be no thing, read where each was said by the prompt and the model make_silver_nodes judges by,
    // and each verdict appended to NodeVerdicts through the Event Hub; Nodes is left as it is.
    public async Task<JsonNode?> JudgeNodesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no words are judged." };
        if (body[NodeJudging.CountOnlyField] is JsonValue only && only.TryGetValue(out bool counting) && counting)
        {
            var counted = await _query(NodeJudging.CountQuery(userId), cancellationToken).ConfigureAwait(false);
            int Count(string name) => counted.Count == 0 ? 0 : counted[0].Int(name);
            return new JsonObject
            {
                ["waiting"] = Count("Mentions"), ["alsoAnotherPart"] = Count("EitherWay"), ["toRead"] = Count("ToRead"), ["wordsToRead"] = Count("Words"),
                ["judged"] = Count("Read"), ["wrong"] = Count("Wrong"),
            };
        }
        int most = body[NodeJudging.MostField] is JsonValue asked && asked.TryGetValue(out int given) ? given : NodeJudging.MostPerCall;
        var all = (await _query(NodeJudging.NextQuery(userId, GraphDrawing.Text(body, NodeJudging.WordField).Trim().ToLowerInvariant(), most), cancellationToken).ConfigureAwait(false))
            .Select(row => new NodeJudging.Mention(row.Text("NodeId") ?? string.Empty, row.Text("TranscriptId") ?? string.Empty, NodeJudging.Saying(row.Text("Prompt") ?? string.Empty, row.Text("NodeId") ?? string.Empty)))
            .ToList();
        if (all.Count == 0)
            return new JsonObject { ["message"] = "Every word that could be something other than a thing has been judged." };

        var mentions = all.Where(mention => mention.Said.Length > 0).ToList();
        string model = await _modelFor(JobModels.SilverNodes, cancellationToken).ConfigureAwait(false);
        DateTime now = _now().UtcDateTime;
        var verdicts = all.Where(mention => mention.Said.Length == 0)
            .Select(mention => new NodeJudging.NodeVerdict(userId, mention.NodeId, mention.TranscriptId, true, NodeJudging.NotAsWritten, string.Empty, now)).ToList();
        long inputTokens = 0, outputTokens = 0;
        string failure = string.Empty;
        IReadOnlyList<(NodeJudging.Mention Mention, NodeJudging.NodeVerdict Verdict)> read = [];
        if (mentions.Count > 0)
        {
            (string text, failure, inputTokens, outputTokens) = await _judgeNodes(model, await _judgePrompt(cancellationToken).ConfigureAwait(false), NodeJudging.Prompt(mentions), cancellationToken).ConfigureAwait(false);
            if (failure.Length == 0 && NodeJudging.Verdicts(userId, mentions, text, model, now) is { } judged)
                read = judged;
            else if (failure.Length == 0)
                failure = "the answer could not be read";
        }
        verdicts.AddRange(read.Select(each => each.Verdict));
        if (verdicts.Count > 0)
            await _sendRecords(verdicts.Select(verdict => SendEvent.Encode(verdict, SendEvent.NodeVerdictKind)).ToList(), cancellationToken).ConfigureAwait(false);
        // The counts alone, since a word of a person's is theirs and Logs is read by others.
        if (read.Count > 0)
            AnswerInvoke.FailureLog?.Info($"{NodeJudging.FunctionName}: {read.Count} words judged, {read.Count(each => !each.Verdict.IsThing)} no thing, on {model}", LogTypes.Function);
        return new JsonObject
        {
            ["message"] = failure.Length > 0 ? $"Judging failed, and these words wait to be read again: {failure}" : $"{read.Count} words judged, {read.Count(each => !each.Verdict.IsThing)} of them no thing where they were said",
            ["words"] = new JsonArray(read.Select(each => (JsonNode)new JsonObject
            {
                ["word"] = each.Mention.NodeId, ["said"] = each.Mention.Said, ["thing"] = each.Verdict.IsThing, ["why"] = each.Verdict.Reason,
            }).ToArray()),
            ["model"] = model, ["inputTokens"] = inputTokens, ["outputTokens"] = outputTokens,
        };
    }

    // MCP tool: a thumb down on a memory of the person asking, by its words, which takes out of use that memory and every one on its line that says the same; none takes the thumb back,
    // and what went with it. Only rows are written, so nothing is lost by a press.
    public async Task<JsonNode?> SetMemoryThumbAsync(JsonObject body, CancellationToken cancellationToken)
    {
        static JsonObject Said(string message) => new() { ["changed"] = 0, ["message"] = message };
        if (Person(body) is not { } userId)
            return Said("No person was named, so nothing is changed.");
        string memory = GraphDrawing.Text(body, MemoryThumbs.MemoryField).Trim(), thumb = GraphDrawing.Text(body, MemoryThumbs.ThumbField).Trim().ToLowerInvariant();
        string tier = ChunkTiers.Choices.Skip(1).FirstOrDefault(each => string.Equals(each, GraphDrawing.Text(body, MemoryThumbs.TierField).Trim(), StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        if (thumb is not (AnswerThumbs.Down or AnswerThumbs.None) || memory.TrimEnd(MemoryThumbs.CutShort[0]).Length == 0)
            return Said($"Give the memory's words, and {AnswerThumbs.Down} or {AnswerThumbs.None}; nothing is changed.");

        bool down = thumb == AnswerThumbs.Down;
        string why = down ? GraphDrawing.Text(body, MemoryThumbs.WhyField).Trim() : string.Empty;
        // An undo, or a why given after the press, goes to what that press took. One that comes before the press has landed looks for the same memories again, and the newer row stands.
        IReadOnlyList<MemoryThumbs.Memory> found = down && why.Length == 0 ? [] : MemoryThumbs.Read(await _query(MemoryThumbs.PressQuery(userId, memory), cancellationToken).ConfigureAwait(false));
        if (found.Count == 0)
            found = await MemoryThumbs.FindAsync(csl => _query(csl, cancellationToken), userId, memory, tier).ConfigureAwait(false);
        if (found.Count == 0)
            return Said("No memory of yours says those words, so nothing is changed.");

        var rows = MemoryThumbs.Rows(userId, found, down, why, _now().UtcDateTime);
        if (!await _sendWhole(rows.Select(row => SendEvent.Encode(row, SendEvent.SilverQuarantineKind)).ToList(), cancellationToken).ConfigureAwait(false))
            return Said("It was too large to be written in one piece, so nothing is changed.");
        string counted = string.Join(", ", found.GroupBy(each => each.Tier, StringComparer.Ordinal).Select(same => $"{same.Count()} {same.Key}"));
        AnswerInvoke.FailureLog?.Info($"{MemoryThumbs.SetFunctionName}: {counted} {(down ? "turned down" : "let back")} by hand", LogTypes.Function);
        return new JsonObject
        {
            ["changed"] = found.Count,
            ["message"] = down ? $"Turned down, and not used again from about half a minute on: {counted}" : $"Let back, and used again from about half a minute on: {counted}",
            ["memories"] = new JsonArray(found.Select(each => (JsonNode)new JsonObject { ["tier"] = each.Tier, ["memory"] = each.Chunk }).ToArray()),
        };
    }

    // MCP tool: what the person asking has turned down by hand and not let back, a press at a time, each with when, why and every memory it took.
    public async Task<JsonNode?> ListMemoryThumbsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so nothing is listed.", ["presses"] = new JsonArray() };
        var presses = MemoryThumbs.Presses(await _query(MemoryThumbs.ListQuery(userId), cancellationToken).ConfigureAwait(false));
        return new JsonObject
        {
            ["presses"] = new JsonArray(presses.Select(press => (JsonNode)new JsonObject
            {
                ["pressed"] = press.At?.UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture), ["why"] = press.Why,
                ["memories"] = new JsonArray(press.Memories.Select(each => (JsonNode)new JsonObject
                {
                    ["tier"] = each.Tier, ["memory"] = each.Chunk, ["keys"] = new JsonArray(each.Keys.Select(key => (JsonNode)key).ToArray()),
                }).ToArray()),
            }).ToArray()),
        };
    }

    // MCP tool: the person asking's chunks named by key filed as jokes, or as another kind to take one back, each turn written again whole through the Event Hub with
    // nothing else changed; Silver standing on jokes alone is ended, and Gold standing on one is named for distill_chunks. A turn goes in one batch, since half a turn
    // written would hide its other half, and the first send that fails stops the call: asked again, it goes on from there.
    public async Task<JsonNode?> MarkJokesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so nothing is changed." };
        string kind = GraphDrawing.Text(body, KeptJokes.KindField).Trim().ToLowerInvariant() is { Length: > 0 } given ? ChunkKinds.Kept(given) : ChunkKinds.Figurative;
        if (!ChunkKinds.All.Contains(kind) || kind == ChunkKinds.Summary)
            return new JsonObject { ["message"] = $"{kind} is not a kind a chunk is filed as, so nothing is changed." };
        var keys = OperationalAnswer.Strings(body, KeptJokes.KeysField).ToHashSet(StringComparer.Ordinal);
        var turnIds = keys.Select(key => key.Split('|')[0]).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0 || turnIds.Count > KeptJokes.MostTurnsMarked)
            return new JsonObject { ["message"] = $"Name the chunks by key, from 1 to {KeptJokes.MostTurnsMarked} turns' at a time; nothing is changed." };

        var marked = new List<IReadOnlyList<ChunkRecord>>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in turnIds.Chunk(KeptJokes.TurnsPerRead))
            foreach (var turn in (await _query(KeptJokes.TurnsQuery(userId, part), cancellationToken).ConfigureAwait(false))
                .Select(row => new ChunkRecord(row.Text("TranscriptId") ?? string.Empty, userId, row.Text("Author") ?? string.Empty, row.Int("Position"), row.Text("Chunk") ?? string.Empty,
                    Vector(row.Raw("Embedding")), row.Time("Created") ?? DateTimeOffset.MinValue, row.Text("Kind") ?? string.Empty))
                .GroupBy(row => row.TranscriptId, StringComparer.Ordinal))
            {
                found.UnionWith(turn.Select(KeptJokes.KeyOf).Where(keys.Contains));
                if (KeptJokes.Marked(turn.ToList(), keys, kind) is { Count: > 0 } rows)
                    marked.Add(rows);
            }

        IReadOnlyList<ChunkRechunking.SilverRow> ended = [];
        IReadOnlyList<KustoRow> gold = [];
        if (kind == ChunkKinds.Figurative && found.Count > 0)
        {
            var earlier = (await _query(KeptJokes.EarlierQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Key") ?? string.Empty);
            ended = ChunkRechunking.Ended(await SilverRowsAsync(userId, ChunkRechunking.StandingOnQuery(userId, found.ToList(), found.Concat(earlier).ToList()), cancellationToken).ConfigureAwait(false),
                [], _now().UtcDateTime);
            gold = await _query(KeptJokes.GoldQuery(userId, found.ToList()), cancellationToken).ConfigureAwait(false);
        }
        var notFiled = new Dictionary<string, string>(StringComparer.Ordinal);
        string failure = string.Empty;
        long write = Chunks.WriteAt(_now());
        foreach (var turn in marked)
            if (failure.Length > 0)
                notFiled[turn[0].TranscriptId] = "not sent, since the send before it failed";
            else
                try
                {
                    if (!await _sendWhole(turn.Select(row => SendEvent.Encode(row with { Write = write }, SendEvent.ChunkKind)).ToList(), cancellationToken).ConfigureAwait(false))
                        notFiled[turn[0].TranscriptId] = "too large to be written in one piece, so none of it was sent";
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    failure = exception.Message;
                    notFiled[turn[0].TranscriptId] = $"the send failed: {failure}";
                }

        // Silver and Gold that touch a turn not filed are left as they are until it is.
        bool Filed(IEnumerable<string> chunkKeys) => !chunkKeys.Any(key => notFiled.ContainsKey(key.Split('|')[0]));
        ended = failure.Length > 0 ? [] : ended.Where(row => Filed(row.BronzeKeys)).ToList();
        gold = failure.Length > 0 ? [] : gold.Where(row => Filed(row.Strings("ChunkKeys"))).ToList();
        if (ended.Count > 0)
            try
            {
                await _sendRecords(ended.Select(row => SendEvent.Encode(row, SendEvent.SilverChunkKind)).ToList(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                failure = $"the Silver was not all ended: {exception.Message}";
                ended = [];
            }

        var filed = found.Where(key => Filed([key])).ToList();
        string message = $"{filed.Count} chunks filed as {ChunkKinds.Shown(kind)}, {ended.Count} Silver ended"
            + (gold.Count > 0 ? $"; {gold.Count} Gold stand on one, so distill their subjects again" : string.Empty)
            + (notFiled.Count > 0 ? $"; {notFiled.Count} turns not filed" : string.Empty)
            + (failure.Length > 0 ? $"; stopped, {failure}. Ask again with the same keys to finish" : string.Empty);
        if (notFiled.Count > 0 || failure.Length > 0)
            AnswerInvoke.FailureLog?.Warn($"{KeptJokes.MarkFunctionName}: {message}", LogTypes.Function);
        else
            AnswerInvoke.FailureLog?.Info($"{KeptJokes.MarkFunctionName}: {message}", LogTypes.Function);
        return new JsonObject
        {
            ["message"] = message,
            ["filedTurns"] = new JsonArray(filed.Select(key => key.Split('|')[0]).Distinct(StringComparer.Ordinal).Select(id => (JsonNode)JsonValue.Create(id)!).ToArray()),
            ["notFiledTurns"] = new JsonArray(notFiled.Select(pair => (JsonNode)new JsonObject { ["turn"] = pair.Key, ["why"] = pair.Value }).ToArray()),
            ["notFound"] = new JsonArray(keys.Except(found).Order(StringComparer.Ordinal).Select(key => (JsonNode)JsonValue.Create(key)!).ToArray()),
            ["endedSilver"] = new JsonArray(ended.Select(row => (JsonNode)JsonValue.Create(row.Chunk)!).ToArray()),
            ["gold"] = new JsonArray(gold.Select(row => (JsonNode)new JsonObject { ["subject"] = row.Text("Subject"), ["chunk"] = row.Text("Chunk") }).ToArray()),
        };
    }

    // A chunk's vector as it is kept, to the places a prompt's is; one that is not there is written back as none.
    private static IReadOnlyList<double> Vector(string raw)
        => raw.StartsWith('[') ? (System.Text.Json.JsonSerializer.Deserialize<double[]>(raw) ?? []).Select(value => Math.Round(value, RecallQueries.VectorPlaces)).ToArray() : [];

    private Task MarkDistilledAsync(string userId, string subject, IReadOnlyList<ChunkDistilling.Statement> statements, string model, CancellationToken cancellationToken)
        => _sendRecords([SendEvent.Encode(ChunkDistilling.DistilledThrough(userId, subject, statements, _now().UtcDateTime, model), SendEvent.GoldChunkKind)], cancellationToken);

    // Private, run by Data Factory's medallion pipeline: for the person named, or everyone with Bronze when the factory names no one, their next turns made into
    // Silver, then, unless Gold is paused, the subjects with new Silver distilled, so the medallion runs and catches up without anyone asking.
    public async Task<JsonNode?> RefineChunksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (await LookFirst.StoppedByAsync(body, _readRuns, _now, (message, _) => { AnswerInvoke.FailureLog?.Error(message, QuietJobs.LogsType); return Task.CompletedTask; }, cancellationToken).ConfigureAwait(false) is { } stopped)
            return new JsonObject { ["message"] = stopped };
        return await ChunkRefining.SkipWhenStoppedAsync(() => RefineAsync(body, cancellationToken), _clusterState,
            line => AnswerInvoke.FailureLog?.Info(line, LogTypes.Function)).ConfigureAwait(false);
    }

    private async Task<JsonNode?> RefineAsync(JsonObject body, CancellationToken cancellationToken)
    {
        DateTimeOffset started = _now();
        var people = new List<string>();
        if (Person(body) is { } named)
            people.Add(named);
        else
            people.AddRange((await _query(ChunkRefining.PeopleQuery, cancellationToken).ConfigureAwait(false)).Select(row => row.Text("UserId") ?? string.Empty).Where(id => id.Length > 0));

        var results = new JsonArray();
        int read = 0, silver = 0, subjects = 0, gold = 0;
        long left = 0;
        foreach (string userId in people)
        {
            var asking = new JsonObject { [NameAskingUser.UserIdField] = userId };
            // One read a run: the mark reaches the table through the Event Hub, and a second read before it lands would make the same turns again.
            SilverTools.Made? made = null;
            if (_silver is not null && ChunkRefining.MayStart(_now() - started, ChunkRefining.SilverBudget))
            {
                made = await _silver.MakeSilverAsync(userId, SilverMaking.Longest - (_now() - started), cancellationToken).ConfigureAwait(false);
                var behind = ChunkRefining.Behind(_now(), made.Oldest);
                string line = ChunkRefining.BehindLine(userId, behind, made.Waiting - made.TurnsRead);
                // Said in Logs since the factory reads the run as Succeeded and the person's memory would stand still unseen.
                if (made.Failure.Length > 0)
                    AnswerInvoke.FailureLog?.Error(FunctionFailureLine.For(ChunkRefining.FunctionName, "made no Silver for " + userId, null, made.Failure), LogTypes.Function);
                else if (behind > ChunkRefining.MostBehind)
                    AnswerInvoke.FailureLog?.Warn($"{line}: {made.Message}", LogTypes.Function);
                else
                    AnswerInvoke.FailureLog?.Info($"{line}: {made.Message}", LogTypes.Function);
                read += made.TurnsRead;
                silver += made.Written;
                left += made.Waiting - made.TurnsRead;
            }

            var picks = new List<string>();
            if (ChunkRefining.GoldPaused is null && ChunkRefining.MayStart(_now() - started, ChunkRefining.RunBudget))
                picks.AddRange((await _query(ChunkDistilling.PicksQuery(userId, ChunkRefining.MostSubjectsPerRun), cancellationToken).ConfigureAwait(false))
                    .Select(row => row.Text("Subject") ?? string.Empty).Where(subject => subject.Length > 0));
            var distilled = new JsonArray();
            foreach (string subject in picks)
            {
                if (!ChunkRefining.MayStart(_now() - started, ChunkRefining.RunBudget))
                    break;
                var asked = asking.DeepClone().AsObject();
                asked[ChunkDistilling.SubjectField] = subject;
                var answer = await DistillChunksAsync(asked, cancellationToken).ConfigureAwait(false) as JsonObject;
                int written = answer?["gold"] is JsonArray facts ? facts.Count : 0;
                subjects++;
                gold += written;
                distilled.Add((JsonNode)new JsonObject { ["subject"] = subject, ["gold"] = written, ["message"] = answer?["message"]?.DeepClone() });
            }

            results.Add((JsonNode)new JsonObject { ["userId"] = userId, ["turnsRead"] = made?.TurnsRead ?? 0, ["silver"] = made?.Message, ["distilled"] = distilled, ["turnsLeft"] = (made?.Waiting ?? 0) - (made?.TurnsRead ?? 0) });
        }

        var (given, vectorsWaiting) = await EmbedMemoriesAsync(started, cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["people"] = results,
            ["vectorsGiven"] = given,
            ["vectorsWaiting"] = vectorsWaiting,
            ["seconds"] = Math.Round((_now() - started).TotalSeconds),
            ["message"] = ChunkRefining.Summary(read, silver, subjects, gold, left),
        };
    }

    // The newest Silver and Gold with no vector given one, a piece at a time while the run has time, and how many still wait. What fails waits for the next
    // run and is said in Logs, never failing the run, since the memories themselves are already written.
    private async Task<(int Given, int Waiting)> EmbedMemoriesAsync(DateTimeOffset started, CancellationToken cancellationToken)
    {
        int given = 0, waiting = 0;
        string failure = string.Empty;
        try
        {
            var missing = await _query(MemoryVectors.MissingQuery, cancellationToken).ConfigureAwait(false);
            waiting = missing.Count == 0 ? 0 : missing[0].Int("Waiting");
            foreach (var piece in missing.Select(row => row.Text("Entity") ?? string.Empty).Where(text => text.Length > 0).Chunk(MemoryVectors.TextsPerPiece))
            {
                if (!ChunkRefining.MayStart(_now() - started, ChunkRefining.RunBudget))
                    break;
                if (given > 0)
                    await Task.Delay(MemoryVectors.PieceEvery, cancellationToken).ConfigureAwait(false);
                var vectors = await _embed(piece, cancellationToken).ConfigureAwait(false);
                var made = piece.Zip(vectors).Where(pair => pair.Second.Vector is { Count: > 0 }).Select(pair => MemoryVectors.Record(pair.First, pair.Second.Vector!, _now())).ToList();
                if (made.Count > 0)
                    await _sendRecords(made.Select(record => SendEvent.Encode(record, SendEvent.EntityVectorKind)).ToList(), cancellationToken).ConfigureAwait(false);
                given += made.Count;
                if (made.Count < piece.Length)
                    failure = vectors.First(vector => vector.Vector is not { Count: > 0 }).Refusal;
                // Refused whole is the allowance spent, which the next piece would only meet again.
                if (made.Count == 0)
                    break;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            failure = ExceptionText.Of(error);
        }
        waiting = Math.Max(0, waiting - given);
        if (failure.Length > 0)
            AnswerInvoke.FailureLog?.Warn($"{ChunkRefining.FunctionName}: {given} memories given a vector, {waiting} waiting for the next run: {failure}", LogTypes.Function);
        else if (given > 0)
            AnswerInvoke.FailureLog?.Info($"{ChunkRefining.FunctionName}: {given} memories given a vector, {waiting} waiting", LogTypes.Function);
        return (given, waiting);
    }

    // MCP tool: the person asking's next Bronze chunks, in whole turns after their read-through mark, handed to the job's model beside the turns Silver
    // Padding names around each, gated, and appended to SilverChunks through the Event Hub with what failed a gate to SilverQuarantine.
    public async Task<JsonNode?> RechunkChunksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no chunks are read." };
        if (body[ChunkRegating.RefusedField] is JsonValue refused && refused.TryGetValue(out bool again) && again)
            return await PutBackRefusedAsync(userId, cancellationToken).ConfigureAwait(false);
        if (body[ChunkRechunking.SayingsField] is JsonArray sayings)
            return await JudgeSayingsAsync(userId, body, sayings, cancellationToken).ConfigureAwait(false);
        return await RechunkAsync(userId, GraphDrawing.Text(body, ChunkDistilling.SubjectField).Trim(), 1, cancellationToken).ConfigureAwait(false);
    }

    // One read of the person's Bronze and the Silver made of it, asked in as many calls side by side as `batches`, or of one subject's in one call. A call that
    // fails keeps back its own turns and those after them: what came before it is written, and the mark stands there. decision-refine-reads-ten-batches-side-by-side
    private async Task<JsonObject> RechunkAsync(string userId, string subject, int batches, CancellationToken cancellationToken)
    {
        var read = (await _query(ChunkRechunking.BronzeQuery(userId, subject, batches), cancellationToken).ConfigureAwait(false))
            .Select(row => new ChunkRechunking.Bronze(row.Text("TranscriptId") ?? string.Empty, row.Text("Author") ?? string.Empty, row.Int("Position"),
                row.Text("Kind") ?? string.Empty, row.Text("Chunk") ?? string.Empty, (row.Time("Created") ?? DateTimeOffset.MinValue).UtcDateTime, []))
            .ToList();
        if (read.Count == 0)
            return new JsonObject { ["read"] = 0, ["message"] = subject.Length > 0 ? $"No Bronze chunk names {subject}, so nothing was read." : "Every Bronze chunk is already rechunked, so nothing was read." };

        var padding = await Task.WhenAll(new[] { RecallRankSetting.SilverPaddingBefore, RecallRankSetting.SilverPaddingAfter }
            .Select(setting => _query(setting.LiveQuery, cancellationToken))).ConfigureAwait(false);
        int before = RecallRankSetting.SilverPaddingBefore.Count(padding[0]);
        int after = RecallRankSetting.SilverPaddingAfter.Count(padding[1]);
        var own = new Dictionary<string, ChunkRechunking.OwnTurn>(StringComparer.Ordinal);
        var turns = new List<ChunkRechunking.PriorTurn>();
        foreach (var row in await _query(ChunkRechunking.TurnsQuery(userId, read.Select(chunk => chunk.TranscriptId).ToList(), before, after), cancellationToken).ConfigureAwait(false))
        {
            DateTime said = (row.Time("Timestamp") ?? DateTimeOffset.MinValue).UtcDateTime;
            if (row.Text("Row") == "own")
                own[row.Text("TranscriptId") ?? string.Empty] = new ChunkRechunking.OwnTurn(said, row.Text("ExchangeId") ?? string.Empty);
            else if (turns.All(turn => turn.ExchangeId.Length == 0 || turn.ExchangeId != row.Text("ExchangeId")))
                turns.Add(new ChunkRechunking.PriorTurn(row.Text("Prompt") ?? string.Empty, row.Text("Response") ?? string.Empty, said, row.Text("ExchangeId") ?? string.Empty));
        }
        // An answer taken back makes no Silver, and the prompt said once with it counts once. decision-an-answer-taken-back-is-left-out-when-memory-is-read
        var replaced = ReplacedTurns.Among(turns.Select(turn => (turn.ExchangeId, (DateTimeOffset?)new DateTimeOffset(turn.Said, TimeSpan.Zero), turn.Prompt, turn.Response)));
        turns.RemoveAll(turn => replaced.Contains(turn.ExchangeId));
        var chunks = ChunkRechunking.WithTurnsAround(read.Where(chunk => !(own.TryGetValue(chunk.TranscriptId, out var turn) && replaced.Contains(turn.ExchangeId))).ToList(),
            own, turns, before, after);
        string LeftOut() => chunks.Count < read.Count ? $", {read.Count - chunks.Count} left out, their answer taken back" : string.Empty;

        DateTime rechunked = _now().UtcDateTime;
        string model = await _modelFor(JobModels.Rechunk, cancellationToken).ConfigureAwait(false);
        if (chunks.Count == 0)
        {
            if (subject.Length == 0)
                await _sendRecords([SendEvent.Encode(ChunkRechunking.ReadThrough(userId, read, rechunked, model), SendEvent.SilverChunkKind)], cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["read"] = read.Count, ["silver"] = new JsonArray(), ["message"] = $"Re-Chunk: {read.Count} Bronze read{LeftOut()}" };
        }
        var calls = subject.Length > 0 ? [chunks] : ChunkRechunking.Batches(chunks);
        using var searches = new SemaphoreSlim(ChunkRefining.SearchesAtOnce);
        var answers = await Task.WhenAll(calls.Select(async call =>
        {
            await searches.WaitAsync(cancellationToken).ConfigureAwait(false);
            (IReadOnlyList<ChunkRechunking.SilverRow> Known, string Error) held;
            try
            {
                held = await KnownAsync(userId, call, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                searches.Release();
            }
            var asked = await ChunkRechunking.AskInPartsAsync(userId, call, rechunked, model, (instruction, prompt, token) => _rechunk(model, instruction, prompt, token), cancellationToken, held.Known).ConfigureAwait(false);
            return (Call: call, held.Known, Unread: held.Error, asked.Outcome, asked.Error);
        })).ConfigureAwait(false);

        var finished = answers.TakeWhile(answer => answer.Outcome is not null).ToList();
        string keptBack = string.Empty;
        if (finished.Count < answers.Length)
        {
            var failed = answers[finished.Count];
            if (finished.Count == 0)
                return new JsonObject { ["read"] = chunks.Count, [RechunkFailure] = failed.Error, ["message"] = $"Re-Chunk failed on {failed.Call.Count} Bronze, so nothing was written: {failed.Error}" };
            DateTime stopped = failed.Call.Min(chunk => chunk.Created);
            keptBack = $"; {read.Count(chunk => chunk.Created >= stopped)} Bronze kept back for the next read, a call having failed: {failed.Error}";
            read = read.Where(chunk => chunk.Created < stopped).ToList();
            chunks = chunks.Where(chunk => chunk.Created < stopped).ToList();
        }
        var outcome = ChunkRechunking.Together(finished.Select(answer => (answer.Outcome, string.Empty)).ToList()).Outcome!;
        var known = finished.SelectMany(answer => answer.Known).ToList();
        string unread = finished.Select(answer => answer.Unread).FirstOrDefault(error => error.Length > 0) ?? string.Empty;
        var (written, unfound) = await WithVectorsAsync(await NewSilverAsync(userId, outcome.Rows, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var misread = outcome.Quarantine.Where(row => row.Reason == ChunkRechunking.Misread).SelectMany(row => row.BronzeKeys).ToList();
        var answered = misread.Concat(outcome.Rows.SelectMany(row => row.BronzeKeys)).ToList();
        IReadOnlyList<ChunkRechunking.SilverRow> ended = answered.Count == 0 ? []
            : ChunkRechunking.Ended(await SilverRowsAsync(userId, ChunkRechunking.StandingOnQuery(userId, chunks.Select(chunk => chunk.Key).ToList(), answered), cancellationToken).ConfigureAwait(false),
                outcome.Rows, rechunked);
        // A subject's call reads a chunk a second time, and so does every call after the read-through mark is given a new number.
        var borneOut = ChunkRechunking.BorneOutOf(userId, chunks, (await _query(ChunkRechunking.MisreadRows(userId), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("Key") ?? string.Empty).ToHashSet(StringComparer.Ordinal),
                misread, rechunked);

        // A subject's turns are read out of order, so they leave the read-through mark where the next call in order expects it.
        var records = written.Concat(ended).Select(row => SendEvent.Encode(row, SendEvent.SilverChunkKind))
            .Concat(outcome.Quarantine.Concat(borneOut).Select(row => SendEvent.Encode(row, SendEvent.SilverQuarantineKind)))
            .Concat(subject.Length > 0 ? Array.Empty<byte[]>() : new[] { SendEvent.Encode(ChunkRechunking.ReadThrough(userId, read, rechunked, model), SendEvent.SilverChunkKind) })
            .ToList();
        await _sendRecords(records, cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["read"] = read.Count,
            ["silver"] = new JsonArray(written.Select(row => (JsonNode)new JsonObject
            {
                ["subject"] = row.Subject,
                ["chunk"] = row.Chunk,
                ["kind"] = ChunkKinds.Shown(row.Kind),
                ["lasting"] = row.Lasting,
                ["count"] = row.Count,
            }).ToArray()),
            ["quarantined"] = QuarantinedRows(outcome),
            ["passed"] = outcome.Passed.Count,
            ["message"] = $"Re-Chunk: {read.Count} Bronze read{LeftOut()}, {written.Count} Silver written, {outcome.Quarantine.Count} quarantined"
                + (misread.Count > 0 ? $", {misread.Count} of them misread chunks" : string.Empty)
                + (borneOut.Count > 0 ? $", {borneOut.Count} chunks once called misread borne out" : string.Empty)
                + (ended.Count > 0 ? $", {ended.Count} earlier Silver ended" : string.Empty)
                + (written.Count(row => known.Any(held => held.SilverId == row.SilverId)) is > 0 and var joined ? $", {joined} joined Silver that said it already" : string.Empty)
                + (unread.Length > 0 ? $"; known Silver was not read: {unread}" : string.Empty)
                + (unfound.Length > 0 ? $"; mends written without a vector: {unfound}" : string.Empty)
                + keptBack,
        };
    }

    // The Silver a call's chunks may repeat; a read that fails leaves the call without it, as every call was before, and the answer says why.
    private async Task<(IReadOnlyList<ChunkRechunking.SilverRow> Known, string Error)> KnownAsync(string userId, IReadOnlyList<ChunkRechunking.Bronze> chunks, CancellationToken cancellationToken)
    {
        try
        {
            return (await SilverRowsAsync(userId, KnownSilver.Query(userId, chunks), cancellationToken).ConfigureAwait(false), string.Empty);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], ExceptionText.Of(error));
        }
    }

    private static JsonArray QuarantinedRows(ChunkRechunking.Outcome outcome)
        => new(outcome.Quarantine.Select(row => (JsonNode)new JsonObject { ["chunk"] = row.Chunk, ["reason"] = row.Reason }).ToArray());

    // rechunk_chunks given its turns and chunks: the same instruction, model and gates, and nothing read from the tables or written to them.
    // decision-a-try-has-the-copy-judge-chunks-with-known-answers
    private async Task<JsonNode?> JudgeSayingsAsync(string userId, JsonObject body, JsonArray sayings, CancellationToken cancellationToken)
    {
        DateTime now = _now().UtcDateTime;
        var chunks = ChunkRechunking.Given(sayings, now);
        if (chunks.Count == 0)
            return new JsonObject { ["read"] = 0, ["message"] = "The sayings hold no chunk, so nothing was judged." };
        string model = await _modelFor(JobModels.Rechunk, cancellationToken).ConfigureAwait(false);
        var (made, error) = await ChunkRechunking.AskInPartsAsync(userId, chunks, now, model, (instruction, prompt, token) => _rechunk(model, instruction, prompt, token), cancellationToken,
            ChunkRechunking.GivenKnown(userId, body[ChunkRechunking.KnownField] as JsonArray, now)).ConfigureAwait(false);
        if (made is not { } outcome)
            return new JsonObject { ["read"] = chunks.Count, [RechunkFailure] = error, ["message"] = $"Re-Chunk failed on {chunks.Count} given chunks: {error}" };
        return new JsonObject
        {
            ["read"] = chunks.Count,
            ["silver"] = new JsonArray(outcome.Rows.Select(row => (JsonNode)new JsonObject { ["subject"] = row.Subject, ["chunk"] = row.Chunk, ["kind"] = ChunkKinds.Shown(row.Kind) }).ToArray()),
            ["quarantined"] = QuarantinedRows(outcome),
            ["message"] = $"Re-Chunk: {chunks.Count} given chunks judged, nothing written",
        };
    }

    // Each mend with its vector, to five places as a prompt's is; one that cannot be embedded is written without it and gets it when its chunk is read again.
    private async Task<(IReadOnlyList<ChunkRechunking.SilverRow> Rows, string Refusal)> WithVectorsAsync(IReadOnlyList<ChunkRechunking.SilverRow> rows, CancellationToken cancellationToken)
    {
        var mended = rows.Where(row => row.Mended).ToList();
        if (mended.Count == 0)
            return (rows, string.Empty);
        IReadOnlyList<TextEmbedding> vectors;
        try
        {
            vectors = await _embed(mended.Select(row => row.Chunk).ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (rows, ExceptionText.Of(error));
        }
        var byId = mended.Zip(vectors).Where(pair => pair.Second.Vector is not null)
            .ToDictionary(pair => pair.First.SilverId, pair => pair.Second.Vector!.Select(value => Math.Round(value, RecallQueries.VectorPlaces)).ToList(), StringComparer.Ordinal);
        return (rows.Select(row => byId.TryGetValue(row.SilverId, out var vector) ? row with { Embedding = vector } : row).ToList(),
            vectors.FirstOrDefault(vector => vector.Vector is null)?.Refusal ?? string.Empty);
    }

    // The rows a call made that Silver does not already hold, each joined with the version it does.
    private async Task<IReadOnlyList<ChunkRechunking.SilverRow>> NewSilverAsync(string userId, IReadOnlyList<ChunkRechunking.SilverRow> rows, CancellationToken cancellationToken)
    {
        IReadOnlyList<ChunkRechunking.SilverRow> current = rows.Count == 0 ? []
            : await SilverRowsAsync(userId, ChunkRechunking.CurrentQuery(userId, rows.Select(row => row.SilverId).ToList()), cancellationToken).ConfigureAwait(false);
        return ChunkRechunking.Revise(current, rows);
    }

    private async Task<IReadOnlyList<ChunkRechunking.SilverRow>> SilverRowsAsync(string userId, string query, CancellationToken cancellationToken)
        => (await _query(query, cancellationToken).ConfigureAwait(false))
            .Select(row => new ChunkRechunking.SilverRow(userId, row.Text("SilverId") ?? string.Empty, row.Text("Subject") ?? string.Empty, row.Text("Chunk") ?? string.Empty,
                row.Text("Kind") ?? string.Empty, row.Flag("Lasting"), 0, row.Strings("BronzeKeys"), row.Strings("TranscriptIds"),
                (row.Time("ValidFrom") ?? DateTimeOffset.MinValue).UtcDateTime, null, true, row.Text("Model") ?? string.Empty, (row.Time("Rechunked") ?? DateTimeOffset.MinValue).UtcDateTime) { Mended = row.Flag("Mended") })
            .ToList();

    // rechunk_chunks asked for refused: what today's gates let through goes to Silver; what they still refuse stays in the quarantine as it is.
    private async Task<JsonNode?> PutBackRefusedAsync(string userId, CancellationToken cancellationToken)
    {
        var refused = (await _query(ChunkRegating.RefusedQuery(userId), cancellationToken).ConfigureAwait(false))
            .Select(row => new ChunkRegating.Refused(row.Text("Subject") ?? string.Empty, row.Text("Fact") ?? string.Empty,
                new ChunkRechunking.Bronze(row.Text("TranscriptId") ?? string.Empty, row.Text("Author") ?? string.Empty, row.Int("Position"),
                    row.Text("Kind") ?? string.Empty, string.Empty, (row.Time("Created") ?? DateTimeOffset.MinValue).UtcDateTime, [])))
            .ToList();
        var outcome = ChunkRegating.Judge(userId, refused, _now().UtcDateTime, await _modelFor(JobModels.Rechunk, cancellationToken).ConfigureAwait(false));
        var written = await NewSilverAsync(userId, outcome.Rows, cancellationToken).ConfigureAwait(false);
        if (written.Count > 0)
            await _sendRecords(written.Select(row => SendEvent.Encode(row, SendEvent.SilverChunkKind)).ToList(), cancellationToken).ConfigureAwait(false);
        var reasons = new JsonObject();
        foreach (var reason in outcome.Quarantine.GroupBy(row => row.Reason, StringComparer.Ordinal).OrderByDescending(same => same.Count()))
            reasons[reason.Key] = reason.Count();
        return new JsonObject
        {
            ["silver"] = new JsonArray(written.Select(row => (JsonNode)new JsonObject { ["subject"] = row.Subject, ["chunk"] = row.Chunk, ["kind"] = ChunkKinds.Shown(row.Kind) }).ToArray()),
            ["stillRefused"] = reasons,
            ["message"] = $"Judged again: {written.Count} refused facts put back in Silver, {outcome.Quarantine.Count} still refused",
        };
    }

    // MCP tool: the person asking's recent turns, or the ones named, chunked again by the live turn's own model or each of ChunkingComparison.Variants, as a live turn is
    // chunked, with each model's chunks, kinds, NONE answers, tokens, seconds and cost; nothing is written but each call's Costs row. Words not saved, or less of eve's own last answer, are tried only here.
    public async Task<JsonNode?> CompareChunkingModelsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no transcripts are read." };
        int? Number(string field) => body[field] is JsonValue given && given.TryGetValue(out int number) ? number : null;
        int asked = ChunkingComparison.TurnsAsked(Number(ChunkingComparison.TurnsField));
        int? ownWordsBefore = Number(ChunkingComparison.OwnWordsBeforeField);
        // The first prompt alone is asked here, so another's words are refused rather than tried by nothing.
        var saved = await _prompts(cancellationToken).ConfigureAwait(false);
        var chunker = PromptTable.Standing(saved).FirstOrDefault(kept => kept.Tier == PromptTable.BronzeChunk && kept.InUse);
        if (chunker is null)
            return new JsonObject { ["message"] = PromptTable.NoneInUse(PromptTable.BronzeChunk) };
        var (unsaved, refusal) = PromptTrial.Unsaved(JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]), saved, [chunker], asBuilt: true);
        if (refusal is not null)
            return new JsonObject { ["message"] = refusal };
        string instruction = PromptTable.InForce(chunker.Prompt, [.. unsaved, .. saved]);
        if (ChunkingComparison.AsksAll(JsonKinds.StringOrNull(body[ChunkingComparison.ModelsField]), unsaved.Count > 0 || ownWordsBefore is not null) is not { } all)
            return new JsonObject { ["message"] = $"Not compared: {ChunkingComparison.ModelsField} is {ChunkingComparison.LiveModel}, for the model a live turn runs on, or {ChunkingComparison.AllModels}." };
        DateTimeOffset now = _now();
        // Read before a model is asked, so this comparison's own calls are never in it.
        var earlier = _query(PromptCosts.SpentQuery(ChunkingComparison.Caller, new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero)), cancellationToken);
        var ids = OperationalAnswer.Strings(body, ChunkingComparison.TranscriptIdsField);
        var rows = _query(ChunkingComparison.TurnsQuery(userId, asked, ids), cancellationToken);
        var ratesRead = _query(CostQuery.BuildRates(EveTables.Rates), cancellationToken);
        var turns = (await rows.ConfigureAwait(false))
            .Select(row => new ChunkingComparison.Turn(row.Text("TranscriptId") ?? string.Empty, (row.Time("Timestamp") ?? DateTimeOffset.MinValue).UtcDateTime,
                row.Text("Person") ?? string.Empty, row.Text("Prompt") ?? string.Empty, row.Text("Pasted") ?? string.Empty, row.Text("Response") ?? string.Empty, row.Text("ConversationId") ?? string.Empty))
            .OrderBy(turn => turn.Said)
            .ToList();
        if (turns.Count == 0)
            return new JsonObject { ["message"] = "No transcript of the person asking was found, so nothing was chunked." };
        var rates = CostRateTable.FromRateRows(await ratesRead.ConfigureAwait(false));
        var earlierInDay = PromptCosts.Spent(await earlier.ConfigureAwait(false), rates, now);
        string person = turns.Select(turn => turn.Person.Trim()).LastOrDefault(name => name.Length > 0) ?? string.Empty;

        using var gate = new SemaphoreSlim(ChunkingComparison.MostCallsAtOnce);
        var catalog = EvaluationTools.EmbeddedCatalog();
        var variants = all ? ChunkingComparison.Variants(catalog) : [ChunkingComparison.Live(catalog, await _modelFor(JobModels.Chunk, cancellationToken).ConfigureAwait(false))];
        async Task<IReadOnlyList<ChunkRechunking.PriorTurn>> Before(ChunkingComparison.Turn turn)
            => (await _query(ChunkPadding.BronzeQuery(userId, turn.ConversationId, turn.TranscriptId, new DateTimeOffset(DateTime.SpecifyKind(turn.Said, DateTimeKind.Utc))), cancellationToken).ConfigureAwait(false))
                .Select(row => new ChunkRechunking.PriorTurn(row.Text("Prompt") ?? string.Empty, row.Text("Response") ?? string.Empty, (row.Time("Timestamp") ?? DateTimeOffset.MinValue).UtcDateTime))
                .ToArray();
        async Task<(string, string, long, long)> Ask(ChunkingComparison.Variant variant, ChunkQuestion question)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var (reply, error, input, output) = await _compare(variant.Model, variant.Thinking, question.Instruction, question.Prompt, cancellationToken).ConfigureAwait(false);
                return (reply, error, input, output);
            }
            finally { gate.Release(); }
        }
        async Task<ChunkingComparison.Outcome> Chunk(ChunkingComparison.Variant variant, ChunkingComparison.Turn turn, IReadOnlyList<ChunkRechunking.PriorTurn> before)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var replies = await Task.WhenAll(ChunkingComparison.Questions(turn, person, before, instruction, ownWordsBefore).Select(question => Ask(variant, question))).ConfigureAwait(false);
            return ChunkingComparison.Tally(replies, clock.ElapsedMilliseconds);
        }
        var outcomes = await Task.WhenAll(turns.Select(async turn =>
        {
            var before = await Before(turn).ConfigureAwait(false);
            return (Turn: turn, ByVariant: await Task.WhenAll(variants.Select(variant => Chunk(variant, turn, before))).ConfigureAwait(false));
        })).ConfigureAwait(false);

        JsonNode? Money(decimal? cost) => cost is { } priced ? JsonValue.Create(Math.Round(priced, 6)) : null;
        decimal? spent = 0m;
        var totals = variants.Select((variant, index) =>
        {
            var byTurn = outcomes.Select(outcome => outcome.ByVariant[index]).ToList();
            long input = byTurn.Sum(one => one.InputTokens), output = byTurn.Sum(one => one.OutputTokens);
            var cost = ChunkingComparison.Cost(rates, variant.Model, now, input, output);
            spent += cost;
            return (JsonNode)new JsonObject
            {
                ["model"] = variant.Name,
                ["chunks"] = byTurn.Sum(one => one.Chunks.Count),
                ["noneAnswers"] = byTurn.Sum(one => one.NoneAnswers),
                ["kinds"] = Kinds(byTurn.SelectMany(one => one.Chunks)),
                ["failed"] = byTurn.Count(one => one.Error.Length > 0),
                ["inputTokens"] = input,
                ["outputTokens"] = output,
                ["costPerTurn"] = Money(cost is { } priced ? (decimal?)(priced / byTurn.Count) : null),
                ["secondsPerTurn"] = Math.Round(byTurn.Average(one => one.Milliseconds) / 1000.0, 1),
            };
        }).ToArray();
        var (day, says) = ChunkingComparison.Spent(spent, earlierInDay);
        return new JsonObject
        {
            ["message"] = $"Compared {turns.Count} transcripts on {(all ? $"{variants.Count} models" : "the live turn's own model")}{(unsaved.Count > 0 ? $", with {chunker.Prompt.Name} in words not saved" : string.Empty)}; nothing was written to Chunks. {says}",
            ["spent"] = Money(spent),
            ["spentInDay"] = Money(day),
            ["models"] = new JsonArray(totals),
            ["turns"] = new JsonArray(outcomes.Select(outcome => (JsonNode)new JsonObject
            {
                ["transcriptId"] = outcome.Turn.TranscriptId,
                ["said"] = outcome.Turn.Said.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["prompt"] = outcome.Turn.Prompt.Length <= 200 ? outcome.Turn.Prompt : outcome.Turn.Prompt[..200],
                ["models"] = new JsonArray(variants.Select((variant, index) =>
                {
                    var one = outcome.ByVariant[index];
                    return (JsonNode)new JsonObject
                    {
                        ["model"] = variant.Name,
                        ["chunks"] = new JsonArray(one.Chunks.Select(line => (JsonNode)JsonValue.Create($"{ChunkKinds.Shown(line.Kind)}: {line.Text}")!).ToArray()),
                        ["noneAnswers"] = one.NoneAnswers,
                        ["error"] = one.Error.Length > 0 ? one.Error : null,
                        ["inputTokens"] = one.InputTokens,
                        ["outputTokens"] = one.OutputTokens,
                        ["cost"] = Money(ChunkingComparison.Cost(rates, variant.Model, now, one.InputTokens, one.OutputTokens)),
                        ["seconds"] = Math.Round(one.Milliseconds / 1000.0, 1),
                    };
                }).ToArray()),
            }).ToArray()),
        };
    }

    private static JsonObject Kinds(IEnumerable<ChunkLine> chunks)
    {
        var kinds = new JsonObject();
        foreach (var group in chunks.GroupBy(line => line.Kind, StringComparer.Ordinal).OrderByDescending(group => group.Count()))
            kinds[ChunkKinds.Shown(group.Key)] = group.Count();
        return kinds;
    }

    // Only the person asking's own turns, as the desktop shows only the person it acts as.
    public async Task<JsonNode?> GetTranscriptsAsync(JsonObject body, CancellationToken cancellationToken)
    {
        string? userId = body[NameAskingUser.UserIdField] is JsonValue user && user.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id) ? id : null;
        if (userId is null)
            return new JsonObject { ["message"] = "No person was named, so no transcripts are read." };
        var zone = DisplayTimeZoneSettings.ResolveZone(JsonKinds.StringOrNull(body["timeZone"])) ?? TimeZoneInfo.Utc;
        var search = TranscriptSearch.Read(OperationalAnswer.Search(body), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_now(), zone).DateTime));
        if (search.Words.Count > TranscriptSearch.MostWords)
            return new JsonObject { ["message"] = TranscriptSearch.TooManyWords };
        int page = OperationalAnswer.Page(body);
        var rows = await _query(search.Query(userId, page, zone), cancellationToken).ConfigureAwait(false);
        var answer = OperationalAnswer.Rows(rows, page, OperationalAnswer.TranscriptColumns, ["Timestamp"]);
        answer["total"] = rows.Count == 0 ? 0 : rows[0].Int("Total");
        answer["words"] = new JsonArray(search.Words.Select(word => (JsonNode?)JsonValue.Create(word)).ToArray());
        answer["day"] = search.Day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return answer;
    }

    // With sourceKeys, sourceSilverIds or sourceTurnIds, a row's sources instead of a page: the Bronze and Silver it names and the person asking's turns behind it.
    public async Task<JsonNode?> GetChunksAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var keys = OperationalAnswer.Strings(body, "sourceKeys");
        var silverIds = OperationalAnswer.Strings(body, "sourceSilverIds");
        var turnIds = OperationalAnswer.Strings(body, "sourceTurnIds");
        if (keys.Count > 0 || silverIds.Count > 0 || turnIds.Count > 0)
            return await GetChunkSourcesAsync(keys, silverIds, turnIds, Person(body), cancellationToken).ConfigureAwait(false);
        if (Person(body) is not { } userId)
            return new JsonObject { ["message"] = "No person was named, so no chunks are read." };
        var page = _query(OperationalAnswer.ChunksQuery(body, userId), cancellationToken);
        var counts = _query(ChunkTiers.CountQuery(userId), cancellationToken);
        var answer = OperationalAnswer.Rows(await page.ConfigureAwait(false), OperationalAnswer.Page(body), OperationalAnswer.ChunkColumns, ["FirstTurn", "LastTurn"], OperationalAnswer.ChunkListColumns);
        var tiers = new JsonObject();
        foreach (var row in await counts.ConfigureAwait(false))
            tiers[row.Text("Tier") ?? string.Empty] = row.Int("Chunks");
        answer["tiers"] = tiers;
        return answer;
    }

    private async Task<JsonNode?> GetChunkSourcesAsync(IReadOnlyList<string> keys, IReadOnlyList<string> silverIds, IReadOnlyList<string> turnIds, string? userId, CancellationToken cancellationToken)
    {
        string? chunksQuery = ChunkTiers.SourceChunksQuery(keys);
        string? turnsQuery = userId is null ? null : ChunkTiers.SourceTurnsQuery(turnIds, userId);
        var chunks = chunksQuery is null ? Task.FromResult<IReadOnlyList<KustoRow>>([]) : _query(chunksQuery, cancellationToken);
        var turns = turnsQuery is null ? Task.FromResult<IReadOnlyList<KustoRow>>([]) : _query(turnsQuery, cancellationToken);
        string? silverQuery = userId is null ? null : ChunkTiers.SourceSilverQuery(silverIds, keys, userId);
        var silver = silverQuery is null ? Task.FromResult<IReadOnlyList<KustoRow>>([]) : _query(silverQuery, cancellationToken);
        return new JsonObject
        {
            ["silver"] = OperationalAnswer.Rows(await silver.ConfigureAwait(false), 0, ["Subject", "Kind", "Chunk", "Rechunked"], ["Rechunked"])["rows"]!.DeepClone(),
            ["chunks"] = OperationalAnswer.Rows(await chunks.ConfigureAwait(false), 0, ["Who", "Kind", "Chunk", "Created"], ["Created"])["rows"]!.DeepClone(),
            ["turns"] = OperationalAnswer.Rows(await turns.ConfigureAwait(false), 0, ["Timestamp", "Prompt", "Response"], ["Timestamp"])["rows"]!.DeepClone(),
            ["shown"] = ChunkTiers.MostSourcesShown,
        };
    }

    // A page of the cache, and with check named, whether check_cache holds that text, the Cache page's test of the read enrich_prompt makes.
    public async Task<JsonNode?> GetCacheAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (GraphDrawing.Text(body, "check") is { Length: > 0 } check)
        {
            var vectors = TextCache.ReadVectors(KustoTable.ReadObjects(await _text(TextCache.CheckQuery([check]), cancellationToken).ConfigureAwait(false)));
            return new JsonObject
            {
                ["check"] = check,
                ["message"] = vectors.TryGetValue(check, out var vector) ? $"Cached: {TextCache.Shown(vector)}" : "Not cached: enrich_prompt would embed it and append it."
            };
        }
        var page = _query(OperationalAnswer.CacheQuery(body), cancellationToken);
        var summary = _query(TextCache.SummaryQuery, cancellationToken);
        var answer = OperationalAnswer.Rows(await page.ConfigureAwait(false), OperationalAnswer.Page(body), OperationalAnswer.CacheColumns, ["Created"]);
        foreach (var row in await summary.ConfigureAwait(false))
        {
            answer["texts"] = row.Int("Texts");
            answer["newest"] = row.Time("Newest")?.ToUniversalTime().ToString("O");
        }
        return answer;
    }

    public async Task<JsonNode?> GetGraphAsync(JsonObject body, CancellationToken cancellationToken)
    {
        var bronze = await BronzeAsync(string.Empty, cancellationToken).ConfigureAwait(false);
        var answer = OperationalAnswer.Rows(await _query(OperationalAnswer.NodesQuery(body, bronze), cancellationToken).ConfigureAwait(false),
            OperationalAnswer.Page(body), OperationalAnswer.NodeColumns, ["Last"]);
        string? edges = OperationalAnswer.EdgesQuery(body, bronze);
        if (edges is not null)
            answer["edges"] = OperationalAnswer.Rows(await _query(edges, cancellationToken).ConfigureAwait(false), 0, OperationalAnswer.EdgeColumns, [])["rows"]!.DeepClone();
        return answer;
    }
}
