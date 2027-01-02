using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// What each prompt did to what a turn became, a step at a time in the order they ran: kept beside the memories and nodes it made, and told by a try in the same words.
// decision-what-each-prompt-did-is-kept-a-step-a-row
public static class PromptSteps
{
    // What a step came to, as a page shows it.
    public const string Added = "Added";
    public const string Written = "Written";
    public const string Rewritten = "Rewritten";
    public const string Changed = "Changed";
    public const string Refused = "Refused";
    public const string Dropped = "Dropped";
    public const string Passed = "Passed";
    public const string Joined = "Joined";
    public const string Unsure = "Unsure";
    public const string FoundNothing = "Found Nothing";
    public const string Unread = "Unread";

    // What became of one word: a thing, no thing, or one whose verdict could not be read.
    public const string Thing = "Thing";
    public const string NoThing = "No Thing";

    // A word as a node prompt left it: why it is no thing, or the node it came out as, its type and the words that went in.
    public sealed record Word(string Text, string Outcome, string Why, string Type, IReadOnlyList<string> From);

    // When a model was asked and how long it took to answer, its wait for a free place left out. One that answered twice has both answers' time.
    public sealed record Call(DateTime AskedAt, int Milliseconds);

    // One prompt and one memory, or one prompt and a turn's words. MemoryId tells a memory from the others of its making and nothing outside it.
    public sealed record Step(string Tier, string Prompt, int Place, int? Version, string Outcome, IReadOnlyList<string> TranscriptIds)
    {
        public string MemoryId { get; init; } = string.Empty;
        public string About { get; init; } = string.Empty;
        public string Before { get; init; } = string.Empty;
        public string After { get; init; } = string.Empty;
        public string Kind { get; init; } = string.Empty;

        // Why it was turned down or taken out, or what of the reply could not be read.
        public string Why { get; init; } = string.Empty;

        // The Bronze the memory names; empty where it names none.
        public IReadOnlyList<string> BronzeKeys { get; init; } = [];
        public IReadOnlyList<Word> Words { get; init; } = [];

        // The call whose answer this is, the same on every step of one answer; null on a row made before calls were timed.
        public Call? Asked { get; init; }

        // When the making it was part of was written; null for one not kept, as a try's is not.
        public DateTime? Made { get; init; }

        // With each word's type by the name it went by then, since a step says what was done and is not read by code.
        public Step Naming(KnownNodeTypes types) => this with { Words = Words.Select(word => word with { Type = word.Type.Length == 0 ? word.Type : types.NameOf(word.Type) }).ToList() };
    }

    // A step as the table keeps it; the names are its columns.
    public sealed record Row(string UserId, IReadOnlyList<string> TranscriptIds, DateTime Made, int Step, string Tier, string Prompt, int Place, int? Version, string Outcome, string MemoryId, string About,
        string Before, string After, string Kind, string Why, IReadOnlyList<string> BronzeKeys, IReadOnlyList<Word> Words, DateTime? AskedAt, int? Milliseconds);

    // One making's steps, numbered in the order they ran, from 1 or after those of it already sent.
    public static IReadOnlyList<Row> Rows(string userId, IReadOnlyList<Step> steps, DateTime made, int after = 0)
        => steps.Select((step, at) => new Row(userId, step.TranscriptIds, made, after + at + 1, step.Tier, step.Prompt, step.Place, step.Version, step.Outcome, step.MemoryId, step.About,
            step.Before, step.After, step.Kind, step.Why, step.BronzeKeys, step.Words, step.Asked?.AskedAt, step.Asked?.Milliseconds)).ToList();

    // A step of the prompt at work on a talk's memories.
    public static Step Of(ModelPrompt prompt, string outcome, SilverMaking.Talk talk, SilverMaking.Draft? draft, IReadOnlyList<string> cites)
    {
        var turns = talk.Turns.Where(turn => cites.Contains(turn.Label, StringComparer.Ordinal)).ToList();
        // One that names no turn could be about any of them, so it goes when any of them does.
        var ids = (turns.Count > 0 ? turns : talk.Turns).Select(turn => turn.TranscriptId).ToList();
        return new Step(PromptTable.SilverChunk.Name, prompt.Key, prompt.Place, prompt.Version, outcome, ids)
        {
            MemoryId = draft?.Id ?? string.Empty, About = draft?.About ?? string.Empty, After = draft?.Memory ?? string.Empty, Kind = draft?.Kind ?? string.Empty,
            BronzeKeys = draft is null ? [] : KeysOf(talk, cites, draft.Chunks),
        };
    }

    // The Bronze a step names, by key; none where it named none, since silver turns down only the lines it points at.
    private static IReadOnlyList<string> KeysOf(SilverMaking.Talk talk, IReadOnlyList<string> cites, IReadOnlyList<string> chunks)
        => (cites.Count == 0 ? talk : talk.About(cites)).Bronze.Where(chunk => chunks.Contains(chunk.Label, StringComparer.Ordinal)).Select(chunk => chunk.Key).ToList();

    // One a reply would add and left out at once, with the lines it was about.
    public static Step LeftOut(ModelPrompt prompt, SilverMaking.Talk talk, string id, JsonObject given, string dropped, IReadOnlyList<string> cites)
        => Of(prompt, dropped.Length > 0 ? Dropped : Unread, talk, null, cites) with
        {
            MemoryId = id, About = ChunkDistilling.Text(given["about"]), Before = ChunkDistilling.Text(given["memory"]), Why = dropped.Length > 0 ? dropped : "it named no turn, or no matter",
            BronzeKeys = KeysOf(talk, cites, SilverMaking.ChunksIn(given, [])),
        };

    // What a reply did to a memory it was handed, by comparing the two: `left` is null for one it took out, whose words end there.
    public static Step Of(ModelPrompt prompt, SilverMaking.Talk talk, SilverMaking.Draft held, SilverMaking.Draft? left, JsonObject? given = null)
    {
        if (left is null)
            return Of(prompt, Dropped, talk, given is null ? held : held with { Chunks = SilverMaking.ChunksIn(given, held.Chunks) }, held.Cites) with { Before = held.Memory, After = string.Empty, Why = given is null ? string.Empty : SilverMaking.DroppedIn(given) };
        bool written = left.Memory != held.Memory;
        bool refused = left.Refused.Count > (written ? 0 : held.Refused.Count);
        string outcome = refused ? Refused : written ? (held.Memory.Length == 0 ? Written : Rewritten) : left.About != held.About || left.Kind != held.Kind ? Changed : Passed;
        return Of(prompt, outcome, talk, left, left.Cites) with { Before = held.Memory, Why = refused ? left.Refused[^1] : string.Empty };
    }

    // Judge Words' step for each turn, a word at a time: a making by hand can read several, and each turn's words are its own.
    public static IEnumerable<Step> Judged(ModelPrompt prompt, IReadOnlyList<NodeMaking.Turn> turns, IReadOnlyList<NodeMaking.Mention> mentions, NodeJudging.Reading read)
        => PerTurn(prompt, turns, mentions, read.Problems, places => places
            .Select(at => read.Wrong.TryGetValue(at, out string? why) ? new Word(mentions[at].Word, NoThing, why, string.Empty, []) : new Word(mentions[at].Word, read.Unread.Contains(at) ? Unread : Thing, string.Empty, string.Empty, [])).ToList(),
            words => words.Any(word => word.Outcome == NoThing) ? Dropped : Passed);

    // Group Words' step for each turn: what each node is called, and which of the turn's words went into it.
    public static IEnumerable<Step> Grouped(ModelPrompt prompt, IReadOnlyList<NodeMaking.Turn> turns, IReadOnlyList<NodeMaking.Mention> things, NodeMaking.Grouped read)
        => PerTurn(prompt, turns, things, read.Problems, places => read.Groups.Select(group => (Group: group, From: group.Places.Where(places.Contains).Select(at => things[at].Word).Distinct(StringComparer.Ordinal).ToList()))
            .Where(each => each.From.Count > 0)
            // A name only another turn's words hold stays with that turn.
            .Select(each => new Word(each.From.Contains(each.Group.Words, StringComparer.Ordinal) ? each.Group.Words : each.From[0], each.From.Count > 1 ? Joined : Passed, string.Empty,
                each.Group.Type.Length > 0 ? each.Group.Type : NodeMaking.OtherType, each.From)).ToList(),
            words => words.Any(word => word.Outcome == Joined) ? Joined : Passed);

    // Join Names' step: each new word with what became of it, and each pair left apart because it was unsure, with why, for the person to settle. It holds the words of its own turns alone:
    // a name an older turn gave the thing would stay here when that turn is erased.
    public static Step NamesJoined(ModelPrompt prompt, IReadOnlyList<NodeTiers.GoldNode> golds, IReadOnlyList<NodeTiers.SilverNode> asked, IReadOnlyList<NodeTiers.GoldNode> known, NodeMaking.GoldReply reply)
    {
        var words = golds.Select(gold => (Gold: gold, From: NewIn(gold, asked))).Where(each => each.From.Count > 0).Select(each => new Word(each.From.Contains(each.Gold.Words, StringComparer.Ordinal) ? each.Gold.Words : each.From[0],
            each.Gold.SilverNodeIds.Count > 1 ? Joined : Passed, string.Empty, each.Gold.Type, each.From)).ToList();
        // The model writes its reason having read the older names too, so one that says any of them is left out whole.
        var older = known.SelectMany(node => node.Names.Append(node.Words)).Except(asked.SelectMany(node => node.Forms.Append(node.Words)), StringComparer.OrdinalIgnoreCase).ToList();
        string Why(string why) => older.Any(name => NodeJudging.Saying(why, name).Length > 0) ? string.Empty : why;
        return new(PromptTable.GoldNode.Name, prompt.Key, prompt.Place, prompt.Version, reply.Unsure.Count > 0 ? Unsure : words.Any(word => word.Outcome == Joined) ? Joined : Passed, Said(asked))
        {
            Words = [.. words, .. reply.Unsure.Select(pair => new Word(string.Join(" / ", pair.Places.Select(at => asked[at].Words)), Unsure, Why(pair.Why), string.Empty, pair.Places.Select(at => asked[at].Words).ToList()))],
        };
    }

    // Improve Names' step: each thing now called by a word of these turns, with what it went by where that is theirs too.
    public static Step NamesImproved(ModelPrompt prompt, IReadOnlyList<NodeTiers.GoldNode> before, IReadOnlyList<NodeTiers.GoldNode> after, IReadOnlyList<NodeTiers.SilverNode> asked)
    {
        var renamed = before.Zip(after).Where(pair => pair.First.Words != pair.Second.Words).ToList();
        return new(PromptTable.GoldNode.Name, prompt.Key, prompt.Place, prompt.Version, renamed.Count > 0 ? Changed : Passed, Said(asked))
        {
            Words = renamed.Select(pair => (pair.First, pair.Second, New: NewIn(pair.Second, asked))).Where(each => each.New.Contains(each.Second.Words, StringComparer.Ordinal))
                .Select(each => new Word(each.Second.Words, Changed, string.Empty, each.Second.Type, each.New.Contains(each.First.Words, StringComparer.Ordinal) ? [each.First.Words] : [])).ToList(),
        };
    }

    // The names a thing was given by the Silver just asked about.
    private static IReadOnlyList<string> NewIn(NodeTiers.GoldNode gold, IReadOnlyList<NodeTiers.SilverNode> asked)
        => asked.Where(node => gold.SilverNodeIds.Contains(node.SilverNodeId, StringComparer.Ordinal)).SelectMany(node => node.Forms).Distinct(StringComparer.Ordinal).ToList();

    private static IReadOnlyList<string> Said(IReadOnlyList<NodeTiers.SilverNode> asked) => asked.SelectMany(node => node.TranscriptIds).Distinct(StringComparer.Ordinal).ToList();

    private static IEnumerable<Step> PerTurn(ModelPrompt prompt, IReadOnlyList<NodeMaking.Turn> turns, IReadOnlyList<NodeMaking.Mention> mentions, IReadOnlyList<string> problems,
        Func<IReadOnlyList<int>, IReadOnlyList<Word>> wordsOf, Func<IReadOnlyList<Word>, string> outcomeOf)
    {
        foreach (var turn in turns)
        {
            var places = Enumerable.Range(0, mentions.Count).Where(at => mentions[at].TranscriptId == turn.TranscriptId).ToList();
            if (places.Count == 0)
                continue;
            var words = wordsOf(places);
            // A problem names a word and not its turn, so among several it is left to the message.
            yield return new Step(PromptTable.SilverNode.Name, prompt.Key, prompt.Place, prompt.Version, outcomeOf(words), [turn.TranscriptId]) { Words = words, Why = turns.Count == 1 ? string.Join("; ", problems) : string.Empty };
        }
    }

    // Each step once, however often the hub delivered it, by tier and then in the order they ran.
    public const string InOrder = " | summarize take_any(*) by Made, Tier, Step | order by Tier asc, Made asc, Step asc";

    // What the prompts did to one of the person's turns.
    public static string Query(string userId, string turnId)
        => $"{EveTables.PromptSteps} | where UserId == {KustoText.Quote(userId)} and TranscriptIds has {KustoText.Quote(turnId)}"
            + InOrder;

    public static Step Read(KustoRow row)
        => new(row.Text("Tier") ?? string.Empty, row.Text("Prompt") ?? string.Empty, row.Int("Place"), row.Number("Version") is { } version ? (int)version : null, row.Text("Outcome") ?? string.Empty, row.Strings("TranscriptIds"))
        {
            MemoryId = row.Text("MemoryId") ?? string.Empty, About = row.Text("About") ?? string.Empty, Before = row.Text("Before") ?? string.Empty, After = row.Text("After") ?? string.Empty,
            Kind = row.Text("Kind") ?? string.Empty, Why = row.Text("Why") ?? string.Empty, BronzeKeys = row.Strings("BronzeKeys"), Words = WordsIn(row.Raw("Words")),
            Asked = row.Time("AskedAt") is { } asked && row.Number("Milliseconds") is { } took ? new Call(asked.UtcDateTime, (int)took) : null,
            Made = row.Time("Made")?.UtcDateTime,
        };

    // The tiers made of a turn whole, so its newest making stands in place of any before it; Gold is made of a subject, and one turn can be in several.
    private static readonly IReadOnlyList<string> MadeOfATurn = [PromptTable.BronzeChunk.Name, PromptTable.BronzeNode.Name, PromptTable.SilverChunk.Name, PromptTable.SilverNode.Name, PromptTable.SilverEdge.Name];

    public static IReadOnlyList<Step> Standing(IReadOnlyList<Step> steps)
    {
        var newest = steps.GroupBy(step => step.Tier, StringComparer.Ordinal).ToDictionary(tier => tier.Key, tier => tier.Max(step => step.Made), StringComparer.Ordinal);
        return steps.Where(step => !MadeOfATurn.Contains(step.Tier, StringComparer.Ordinal) || step.Made == newest[step.Tier]).ToList();
    }

    private static IReadOnlyList<Word> WordsIn(string json) => json.Length > 0 && json[0] == '[' ? JsonSerializer.Deserialize<List<Word>>(json) ?? [] : [];

    private static JsonArray Lines(IEnumerable<string> lines) => new(lines.Select(line => (JsonNode?)line).ToArray());

    // A step as a page is given it, a kept one and a try's alike; its Bronze goes by the key a turn's own memories carry.
    public static JsonObject Json(Step step, string turnId)
    {
        var told = new JsonObject { ["tier"] = step.Tier, ["prompt"] = PromptTable.NameOf(step.Prompt), ["key"] = step.Prompt, ["place"] = step.Place, ["version"] = step.Version, ["outcome"] = step.Outcome, ["why"] = step.Why };
        if (step.Tier is NodeTiers.BronzeNodeTier or NodeTiers.SilverNodeTier or NodeTiers.SilverEdgeTier or NodeTiers.GoldNodeTier or NodeTiers.GoldEdgeTier)
            told["words"] = new JsonArray(step.Words.Select(word => (JsonNode?)new JsonObject { ["word"] = word.Text, ["outcome"] = word.Outcome, ["why"] = word.Why, ["type"] = word.Type, ["from"] = Lines(word.From) }).ToArray());
        else
            (told["memoryId"], told["about"], told["before"], told["after"], told["kind"], told["from"]) = (step.MemoryId, step.About, step.Before, step.After, step.Kind.Length == 0 ? string.Empty : ChunkKinds.Shown(step.Kind),
                Lines(step.BronzeKeys.Where(key => key.StartsWith(turnId + "|", StringComparison.Ordinal)).Select(key => key[(turnId.Length + 1)..])));
        if (step.Made is { } made)
            told["made"] = made.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        if (step.Asked is { } call)
            (told["askedAt"], told["milliseconds"]) = (call.AskedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture), call.Milliseconds);
        return told;
    }
}
