using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// try_prompts: words typed on the Prompts page put through each tier's prompts as a turn would be, with what every call was given and gave.
// Each answer goes one step further and the page hands the replies back, so a step shows as it ends and nothing is kept. decision-a-try-runs-the-real-prompts-and-keeps-nothing
public static class PromptTrial
{
    public const string FunctionName = "try_prompts";

    // Its own name in Costs, so a try is never averaged into what a prompt's real calls cost.
    public const string Caller = "try-prompts";

    public const string SaidField = "said";
    public const string SaidAtField = "saidAt";
    public const string UnsavedField = "unsaved";
    public const string RepliesField = "replies";

    public const int MostCharacters = 20_000;

    // More calls than this is no try of one message, and each one costs.
    public const int MostCalls = 80;

    // The turn a try stands for, whose id is in no table.
    public const string TranscriptId = "try";

    // The prompts a try runs, in the order of their tiers: every one in use in the table, so one added there is tried with nothing more to change here.
    public static IReadOnlyList<PromptTable.Kept> Prompts(IReadOnlyList<PromptTable.Version> versions) => PromptTable.Standing(versions).Where(kept => kept.InUse && kept.Tier.Tried).ToList();

    // One call a try made: which prompt, what it was given, what came back or why nothing did, its cost, null when its model has no price, its time, and when it was asked, so those asked side by side are not added up.
    public sealed record Call(string Key, string Prompt, string Given, string Gave, string Error, decimal? Cost, long Milliseconds, string AskedAt = "");

    // What tells one call from another: the words sent and what they were given, so a reply is used again only where nothing that made it has changed.
    public static string KeyOf(ModelPrompt prompt, string given)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{prompt.Key}\n{prompt.Sent}\n\n{given}"))).ToLowerInvariant()[..32];

    public static JsonObject Json(Call call) => new()
    {
        ["key"] = call.Key, ["prompt"] = call.Prompt, ["given"] = call.Given, ["gave"] = call.Gave, ["error"] = call.Error, ["cost"] = call.Cost is { } cost ? Math.Round(cost, 8) : null, ["milliseconds"] = call.Milliseconds, ["askedAt"] = call.AskedAt,
    };

    // A call as the page shows it: the memories its reply holds, each with its kind, read as eve reads them, and the rest of the reply as it came, empty where nothing else is in it.
    public static JsonObject Shown(Call call, PromptTable.Tier? tier)
    {
        var (chunks, rest) = tier == PromptTable.BronzeChunk ? OfBronze(call.Gave) : tier == PromptTable.SilverChunk ? OfSilver(call.Gave) : ([], call.Gave);
        var shown = Json(call);
        shown["chunks"] = new JsonArray(chunks.Select(chunk => (JsonNode?)new JsonObject { ["kind"] = ChunkKinds.Shown(chunk.Kind), ["words"] = chunk.Text }).ToArray());
        shown["rest"] = rest;
        return shown;
    }

    private static (IReadOnlyList<ChunkLine> Chunks, string Plain) OfBronze(string reply)
        => TurnSummary.Clean(reply).Length > 0 && Chunks.Lines(reply) is { Count: > 0 } lines ? (lines, string.Empty) : ([], reply);

    // One a reply wrote and neither refuses nor drops is a memory; a matter with no words yet and a reason one was turned down are not.
    private static (IReadOnlyList<ChunkLine> Chunks, string Plain) OfSilver(string reply)
    {
        var given = SilverMaking.ReadChanges(reply) ?? [];
        var written = given.Where(one => ChunkDistilling.Text(one["memory"]).Length > 0 && !SilverMaking.TurnsDown(one)).ToList();
        if (written.Count == 0)
            return ([], reply);
        var others = given.Except(written).Select(one => one.DeepClone()).ToArray();
        return (written.Select(one => new ChunkLine(SilverMaking.KindOf(one["kind"]), ChunkDistilling.Text(one["memory"]))).ToList(),
            others.Length == 0 ? string.Empty : new JsonObject { ["memories"] = new JsonArray(others) }.ToJsonString());
    }

    private static JsonNode? Parsed(string? text)
    {
        try { return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

    // The replies handed back, in the order they were first given; one that can't be read is left out, and its call is made again.
    public static IReadOnlyList<Call> Replies(string? json)
        => (Parsed(json) as JsonArray ?? []).OfType<JsonObject>().Where(one => Text(one["key"]).Length > 0)
            .Select(one => new Call(Text(one["key"]), Text(one["prompt"]), string.Empty, Text(one["gave"]), Text(one["error"]),
                one["cost"] is JsonValue cost && cost.TryGetValue(out decimal paid) ? paid : null, one["milliseconds"] is JsonValue time && time.TryGetValue(out long took) ? took : 0, Text(one["askedAt"]))).ToList();

    // Words not saved yet, each as a version of its prompt ahead of the saved one; refused as a save would be, since a reply eve can't read shows nothing.
    // Each runs though its prompt is off; with asBuilt, one given no words runs as eve's code has it now, or on those it has where it is not eve's own.
    public static (IReadOnlyList<PromptTable.Version> Versions, string? Refusal) Unsaved(string? json, IReadOnlyList<PromptTable.Version> saved, IReadOnlyList<PromptTable.Kept>? among = null, bool asBuilt = false)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ([], null);
        if (Parsed(json) is not JsonObject given)
            return ([], $"Not tried: {UnsavedField} is not a JSON object of each prompt's name and its words.");
        var versions = new List<PromptTable.Version>();
        var prompts = among ?? Prompts(saved);
        foreach (var (name, words) in given)
        {
            if ((prompts.FirstOrDefault(kept => string.Equals(kept.Prompt.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? prompts.FirstOrDefault(kept => string.Equals(kept.Prompt.Key, name.Trim(), StringComparison.OrdinalIgnoreCase))) is not { } kept)
                return ([], $"Not tried: {name} is not one of the prompts a try runs, which are {string.Join("; ", prompts.Select(each => each.Prompt.Name))}.");
            string text = Text(words).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            var built = asBuilt && text.Length == 0 ? PromptTable.All.FirstOrDefault(each => PromptTable.IdOf(each.Prompt) == PromptTable.IdOf(kept.Prompt))?.Prompt ?? kept.Prompt : null;
            text = built?.Words ?? text;
            if (PromptTable.Refusal(kept.Prompt, text) is { } refusal)
                return ([], $"{kept.Prompt.Name}: " + refusal.Replace("Not saved", "Not tried", StringComparison.Ordinal));
            string id = PromptTable.IdOf(kept.Prompt);
            versions.Add((saved.FirstOrDefault(version => version.PromptId == id) ?? new PromptTable.Version(id, 0, default, string.Empty, string.Empty, text)) with { Words = text, Off = false, Reads = (built ?? kept.Prompt).Reads });
        }
        return (versions, null);
    }

    // A tier's prompts in use, with those named in `unsaved` as it words them, on or off; or why it can't be tried.
    public static (IReadOnlyList<ModelPrompt> Prompts, string? Refusal) InUse(PromptTable.Tier tier, string? unsaved, IReadOnlyList<PromptTable.Version> saved)
    {
        var (tried, refusal) = Unsaved(unsaved, saved, PromptTable.Standing(saved).Where(kept => kept.Tier == tier).ToList(), asBuilt: true);
        var prompts = refusal is null ? PromptTable.InUse(tier, [.. tried, .. saved]) : [];
        return (prompts, refusal ?? (prompts.Count == 0 ? PromptTable.NoneInUse(tier) : null));
    }

    // What the prompts left out of a talk, in the order it was found: the matter, the prompt that ended it, how and why, its words where it had any, and the Bronze it was about.
    public static JsonArray LeftOut(SilverMaking.Talk talk, IReadOnlyList<PromptSteps.Step> steps, IReadOnlyList<SilverMaking.Draft> kept, IReadOnlyList<ModelPrompt> prompts)
        => new(steps.Where(step => step.MemoryId.Length > 0 && kept.All(draft => draft.Id != step.MemoryId)).GroupBy(step => step.MemoryId, StringComparer.Ordinal)
            .Select(each => each.LastOrDefault(step => step.Why.Length > 0) ?? each.Last())
            .Select(step => (JsonNode?)new JsonObject
            {
                ["about"] = step.About, ["prompt"] = prompts.FirstOrDefault(prompt => prompt.Key == step.Prompt)?.Name ?? step.Prompt, ["outcome"] = step.Outcome, ["why"] = step.Why,
                ["memory"] = step.After.Length > 0 ? step.After : step.Before, ["bronze"] = Lines(talk.Bronze.Where(chunk => step.BronzeKeys.Contains(chunk.Key, StringComparer.Ordinal)).Select(chunk => chunk.Chunk)),
            }).ToArray());

    // The Bronze a turn's replies make, as Silver is shown it: a figure of speech is kept and never remembered.
    public static IReadOnlyList<SilverMaking.Bronze> Bronze(IEnumerable<string> replies)
        => Chunks.Lines(string.Join("\n", replies.Where(reply => TurnSummary.Clean(reply).Length > 0).Select(reply => reply.Trim()))).Where(line => !ChunkKinds.NotMeant.Contains(line.Kind))
            .Select((line, at) => new SilverMaking.Bronze($"C{(at + 1).ToString(CultureInfo.InvariantCulture)}", TranscriptId, $"{TranscriptId}|{at + 1}", line.Text)).ToList();

    // The typed words as the turn a node is made from, and each word the graph would take from them with the Bronze that says it.
    public static (NodeMaking.Turn Turn, IReadOnlyList<NodeMaking.Mention> Mentions) Nodes(string said, DateTimeOffset saidAt, IEnumerable<string> words, IReadOnlyList<SilverMaking.Bronze> bronze)
        => (new NodeMaking.Turn(TranscriptId, saidAt, said, []), words.Select(word => new NodeMaking.Mention(TranscriptId, word, NodeJudging.Saying(said, word) is { Length: > 0 } sentence ? sentence : NodeJudging.NotAsWritten,
            bronze.Where(chunk => NodeJudging.Saying(chunk.Chunk, word).Length > 0).Select(chunk => chunk.Chunk).ToList())).ToList());

    // A node as the page shows it: its words, every form they were said in, its type and the Bronze that says them.
    public static JsonObject Json(NodeMaking.Group group, IReadOnlyList<NodeMaking.Mention> mentions, KnownNodeTypes types)
    {
        var behind = group.Places.Select(at => mentions[at]).ToList();
        return new()
        {
            ["words"] = group.Words.Length > 0 ? group.Words : behind[0].Word, ["forms"] = Lines(behind.Select(mention => mention.Word).Distinct(StringComparer.Ordinal)),
            ["type"] = types.NameOf(group.Type.Length > 0 ? group.Type : NodeMaking.OtherType), ["bronze"] = Lines(behind.SelectMany(mention => mention.ChunkIds).Distinct(StringComparer.Ordinal)),
        };
    }

    // The words left out, each with why, as the page shows them.
    public static JsonArray Wrong(NodeMaking.SilverReply reply, IReadOnlyList<NodeMaking.Mention> mentions)
        => new(reply.Wrong.OrderBy(each => each.Key).Select(each => (JsonNode?)new JsonObject { ["word"] = mentions[each.Key].Word, ["why"] = each.Value }).ToArray());

    private static JsonArray Lines(IEnumerable<string> lines) => new(lines.Select(line => (JsonNode?)line).ToArray());

    // A memory as the page shows it: its words, its kind, the Bronze beneath it and the words said that it rests on.
    public static JsonObject Json(SilverMaking.Talk talk, SilverMaking.Draft draft) => new()
    {
        ["memory"] = draft.Memory, ["kind"] = ChunkKinds.Shown(draft.Kind), ["bronze"] = Lines(talk.Beneath(draft).Select(chunk => chunk.Chunk)),
        ["words"] = Lines(draft.Proofs.Select(proof => proof.Words).Where(words => words.Length > 0).Distinct(StringComparer.Ordinal)),
    };
}
