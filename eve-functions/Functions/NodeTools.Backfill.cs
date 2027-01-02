using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// The older turns' nodes, by the code a turn's are made with as it lands.
public sealed partial class NodeTools
{
    // What one older turn came to, Bronze and the Silver made of it, or why there is none.
    private sealed record OlderRead(NodeBackfill.Turn Turn, MakeBronzeNodes.Made? Bronze, SilverMade? Silver, string Failure)
    {
        public int Things => Bronze?.Things.Count(node => node.Author == TranscriptLanes.UserAuthor) ?? 0;
    }

    // The turns written moments ago, whose rows may not have landed, so the next batch doesn't take them again.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _justRead = new(StringComparer.Ordinal);

    private IReadOnlyList<string> JustRead()
    {
        foreach (var old in _justRead.Where(each => _now() - each.Value > TimeSpan.FromMinutes(15)).ToList())
            _justRead.TryRemove(old);
        return _justRead.Keys.ToList();
    }

    // MCP tool: up to ten older turns that hold a word or one of its family, or ten named ones, read by Bronze Node and then by Silver Node. Only tried, Gold is made of them too; written,
    // the clock makes it. A batch tried again is named by its turns, since what was left alone is still next.
    public async Task<JsonNode?> BackfillNodesAsync(JsonObject body, CancellationToken cancellationToken)
    {
        if (Person(body) is not { } userId)
            return Said("No person was named, so no turns are read.");
        string word = GraphDrawing.Text(body, NodeMaking.WordField).Trim().ToLowerInvariant();
        var named = OperationalAnswer.Strings(body, NodeMaking.TurnsField).Distinct(StringComparer.Ordinal).ToList();
        int most = body[NodeBackfill.MostField] is JsonValue asked && asked.TryGetValue(out int given) ? given : NodeBackfill.MostTurns;
        if (word.Length > 0 == named.Count > 0 || named.Count > NodeBackfill.MostTurns || most is < 1 or > NodeBackfill.MostTurns)
            return Said($"Name either a word, with how many turns from 1 to {NodeBackfill.MostTurns}, or up to {NodeBackfill.MostTurns} turns by id; nothing was read.");
        bool write = Asked(body, NodeMaking.WriteField);
        string unsaved = JsonKinds.StringOrNull(body[PromptTrial.UnsavedField]) ?? string.Empty;
        if (write && unsaved.Trim().Length > 0)
            return Said("Words that are not saved are only tried, so nothing made by them is written; nothing was read.");
        if (_bronze is null || !await _byPrompt(cancellationToken).ConfigureAwait(false))
            return Said("Bronze Nodes From The Prompt is off, so what the prompt names would be used by nobody; nothing was read.");
        var saved = await _prompts(cancellationToken).ConfigureAwait(false);
        var tiers = new[] { PromptTable.BronzeNode, PromptTable.SilverNode, PromptTable.GoldNode };
        var (tried, refusal) = PromptTrial.Unsaved(unsaved, saved, PromptTable.Standing(saved).Where(kept => tiers.Contains(kept.Tier)).ToList(), asBuilt: true);
        if (refusal is not null)
            return Said(refusal);
        // Words not saved yet stand first, so they are the ones found.
        IReadOnlyList<PromptTable.Version> versions = [.. tried, .. saved];

        var family = word.Length == 0 ? [] : NodeBackfill.Family(word);
        var rows = await _query(named.Count > 0 ? NodeBackfill.NamedQuery(userId, named) : NodeBackfill.NextQuery(userId, _now(), JustRead(), family, most), cancellationToken).ConfigureAwait(false);
        var turns = NodeBackfill.Turns(rows);
        if (turns.Count == 0)
            return Said(word.Length > 0 ? $"No older turn of yours that says {string.Join(", ", family.Take(4))} is left to read." : "None of those turns is yours with words in it, so nothing was read.");
        if (write && named.Count > 0 && named.Any(JustRead().Contains))
            return Said("Some of those turns were written moments ago, so they would stand twice; nothing was read.");
        if (write && named.Count > 0 && (await _query(NodeBackfill.ReadQuery(userId, named), cancellationToken).ConfigureAwait(false)).Count is > 0 and int read)
            return Said($"{read} of those turns are read already, so they would stand twice; nothing was read.");

        var made = await ReadOlderAsync(userId, turns, versions, write, cancellationToken).ConfigureAwait(false);
        var silver = made.SelectMany(each => each.Silver?.Nodes ?? []).ToList();
        var types = await _types(cancellationToken).ConfigureAwait(false);
        var gold = write || silver.Count == 0 ? null : await GoldAsync(userId, silver, versions, cancellationToken).ConfigureAwait(false);
        int failed = made.Count(each => each.Failure.Length > 0), held = (int)(rows[0].Number("Held") ?? 0);
        string did = $"{made.Count - failed} older turns read, {made.Sum(each => each.Things)} things named, {silver.Count} Silver nodes{(gold is null ? string.Empty : $", {gold.Nodes.Count} Gold nodes")}, {(write ? "written" : "nothing was written")}{(failed == 0 ? string.Empty : $", {failed} failed")}";
        AnswerInvoke.FailureLog?.Info($"{NodeBackfill.ToolName}: {did}", LogTypes.Function);
        return new JsonObject
        {
            ["message"] = did, ["written"] = write && failed < made.Count, ["words"] = Listed(family), ["left"] = Math.Max(0, held - (write ? made.Count - failed : 0)),
            ["turns"] = new JsonArray(made.Select(each => (JsonNode)new JsonObject
            {
                ["turn"] = each.Turn.TranscriptId, ["when"] = each.Turn.Said.ToString("o"), ["said"] = each.Turn.Prompt, ["failed"] = each.Failure,
                ["bronze"] = Listed((each.Bronze?.Things ?? []).Where(node => node.Author == TranscriptLanes.UserAuthor).Select(node => $"{node.Words} ({types.NameOf(node.TypeId)})")),
                ["edges"] = Listed((each.Bronze?.Edges ?? []).Where(edge => edge.Author == TranscriptLanes.UserAuthor).Select(edge => $"{edge.SourceId} {(edge.Denied ? BronzeNodeMaking.NotWord : string.Empty)}{edge.Type} {edge.TargetId}")),
                ["silver"] = Listed((each.Silver?.Nodes ?? []).Select(node => $"{node.Words} ({types.NameOf(node.Type)}): {string.Join(", ", node.Forms)}")),
            }).ToArray()),
            ["gold"] = new JsonArray((gold?.Nodes ?? []).Select(node => (JsonNode)Shown(node, gold!.Prompts, types)).ToArray()),
            ["goldFailed"] = gold?.Failure ?? string.Empty,
        };
    }

    // Private, run by Data Factory's clock through run_waiting_jobs: the next few older turns, a word and its family at a time, up to Older Turns A Day.
    // What it did in a line, null while that is 0 or nothing is left, when no model is asked. Gold takes the Silver by the clock's own run.
    public async Task<string?> BackfillDueAsync(Func<bool> more, CancellationToken cancellationToken)
    {
        int most = RecallRankSetting.NodeBackfillTurns.Count(await _query(RecallRankSetting.NodeBackfillTurns.LiveQuery, cancellationToken).ConfigureAwait(false));
        if (most == 0 || _bronze is null)
            return null;
        if (!await _byPrompt(cancellationToken).ConfigureAwait(false))
            return "older turns wait while Bronze Nodes From The Prompt is off";
        var now = _now();
        var (read, things, silver, left, told) = (0, 0, 0, 0, string.Empty);
        foreach (string userId in (await _query(NodeMaking.PeopleQuery(DateTimeOffset.UnixEpoch), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("UserId") ?? string.Empty).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal))
        {
            if (!more())
                break;
            var (today, waiting) = (await _query(NodeBackfill.DoneQuery(userId, now), cancellationToken).ConfigureAwait(false)).Select(row => (row.Number("Turns") ?? 0, row.Number("Waiting") ?? 0)).FirstOrDefault();
            int room = Math.Min(NodeBackfill.MostTurns, most - (int)today);
            if (room <= 0 || waiting >= NodeBackfill.MostWaiting)
                continue;
            var tries = _backfillTries is null ? GoldMaking.Failed.None : await _backfillTries.ReadAsync(cancellationToken).ConfigureAwait(false);
            string word = (await _query(NodeBackfill.WordQuery(userId, now, tries), cancellationToken).ConfigureAwait(false)).Select(row => row.Text("NodeId")).FirstOrDefault() ?? string.Empty;
            // Turns with no word on the graph come last, by their time alone.
            var rows = await _query(NodeBackfill.NextQuery(userId, now, [.. tries.Left, .. JustRead()], word.Length == 0 ? [] : NodeBackfill.Family(word), room), cancellationToken).ConfigureAwait(false);
            if (rows.Count == 0)
                continue;
            var made = await ReadOlderAsync(userId, NodeBackfill.Turns(rows), await _prompts(cancellationToken).ConfigureAwait(false), true, cancellationToken).ConfigureAwait(false);
            var failed = made.Where(each => each.Failure.Length > 0).ToList();
            read += made.Count - failed.Count;
            things += made.Except(failed).Sum(each => each.Things);
            silver += made.Except(failed).Sum(each => each.Silver?.Nodes.Count ?? 0);
            left += (int)(rows[0].Number("Left") ?? 0) - (made.Count - failed.Count);
            if (failed.Count > 0)
                told += ClockTries.Told(failed.Count, _backfillTries is null ? 0 : await _backfillTries.FailedAsync(failed.Select(each => each.Turn.TranscriptId).ToList(), cancellationToken).ConfigureAwait(false), failed[0].Failure);
        }
        return read == 0 && told.Length == 0 ? null : $"{read} older turns read, {things} things named, {silver} Silver nodes, {left} turns left{told}";
    }

    private async Task<IReadOnlyList<OlderRead>> ReadOlderAsync(string userId, IReadOnlyList<NodeBackfill.Turn> turns, IReadOnlyList<PromptTable.Version> versions, bool write, CancellationToken cancellationToken)
    {
        var ids = turns.Select(turn => turn.TranscriptId).ToList();
        var person = RowsAsync(userId, cancellationToken);
        var own = _query(NodeMaking.TurnsQuery(userId, ids), cancellationToken);
        var chunks = _query(NodeMaking.ChunksQuery(userId, ids), cancellationToken);
        var excluded = _query(NodeBackfill.ExcludedQuery, cancellationToken);
        await Task.WhenAll(person, own, chunks, excluded).ConfigureAwait(false);
        var (heard, kept, rows) = (NodeMaking.Turns(own.Result), chunks.Result, person.Result);
        var left = excluded.Result.Select(row => row.Text("Word") ?? string.Empty).ToHashSet(StringComparer.Ordinal);
        return await Task.WhenAll(turns.Select(async turn =>
        {
            try
            {
                return await ReadOlderAsync(userId, turn, heard.Where(each => each.TranscriptId == turn.TranscriptId).ToList(), kept, left, rows, versions, write, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                return new OlderRead(turn, null, null, ExceptionText.Of(exception));
            }
        })).ConfigureAwait(false);
    }

    // One older turn read as a new one is, with what was said just before it. Its Bronze and its Silver are kept in one piece or not at all, so a turn is read or it isn't.
    private async Task<OlderRead> ReadOlderAsync(string userId, NodeBackfill.Turn turn, IReadOnlyList<NodeMaking.Turn> heard, IReadOnlyList<KustoRow> chunks, IReadOnlySet<string> excluded, BronzeRows rows, IReadOnlyList<PromptTable.Version> versions, bool write,
        CancellationToken cancellationToken)
    {
        async Task<ChunkQuestions.Turn> asked() => new(rows.Person, TranscriptPlaceholders.Prompt(turn.Prompt, turn.Pasted), turn.Response,
            (await _query(ChunkPadding.BronzeQuery(userId, turn.ConversationId, turn.TranscriptId, turn.Said), cancellationToken).ConfigureAwait(false))
                .Select(row => new ChunkRechunking.PriorTurn(row.Text("Prompt") ?? string.Empty, row.Text("Response") ?? string.Empty, row.Time("Timestamp")?.UtcDateTime ?? DateTime.MinValue)).ToArray());
        long at = Chunks.WriteAt(_now());
        if (await _bronze!.RunAsync(turn.TranscriptId, userId, turn.Said, at, asked, cancellationToken, versions).ConfigureAwait(false) is not { } bronze)
            return new(turn, null, null, "Bronze Node is off");
        if (bronze.Nodes.All(node => node.Author != TranscriptLanes.UserAuthor))
            return new(turn, bronze, null, bronze.Failures.FirstOrDefault() ?? "nothing came back");

        string prompt = heard.FirstOrDefault()?.Prompt ?? turn.Prompt;
        var mentions = bronze.Things.Where(node => node.Author == TranscriptLanes.UserAuthor && !excluded.Contains(node.NodeId))
            .Select(node => new NodeMaking.Mention(turn.TranscriptId, node.NodeId, BronzeNodeMaking.SayingOf(node.NodeId, prompt, rows.Person), NodeMaking.ChunkIds(chunks, turn.TranscriptId, node.NodeId, rows)) { ByPrompt = true }).ToList();
        SilverMade? silver = null;
        if (mentions.Count > 0)
        {
            silver = await SilverAsync(userId, new Waiting(heard, mentions, mentions.Count, chunks.Count, rows), cancellationToken, versions).ConfigureAwait(false);
            if (silver.Nodes.Count + silver.Verdicts.Count == 0)
                return new(turn, bronze, null, silver.Failure.Length > 0 ? silver.Failure : silver.Problems.FirstOrDefault() ?? "no Silver came back");
        }
        if (!write)
            return new(turn, bronze, silver, string.Empty);
        var (_, kept) = await WriteAsync([.. bronze.Nodes.Select(node => SendEvent.Encode(node, SendEvent.BronzeNodeKind)), .. bronze.Edges.Select(edge => SendEvent.Encode(edge, SendEvent.BronzeEdgeKind)),
                .. (silver?.Verdicts ?? []).Select(verdict => SendEvent.Encode(verdict, SendEvent.NodeVerdictKind)), .. (silver?.Nodes ?? []).Select(node => SendEvent.Encode(node, SendEvent.SilverNodeKind))],
            bronze.Things.Select(node => node.NodeId).Concat((silver?.Nodes ?? []).Select(node => node.Words)), cancellationToken,
            [.. PromptSteps.Rows(userId, bronze.Steps, DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime), .. silver?.Steps ?? []]).ConfigureAwait(false);
        if (kept.StartsWith("too large", StringComparison.Ordinal))
            return new(turn, bronze, silver, kept);
        _justRead[turn.TranscriptId] = _now();
        return new(turn, bronze, silver, string.Empty);
    }
}
