using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// The prompts whose words are data: each save is a new row of the Prompts table, one version up, and the newest is what a model is sent.
// decision-a-prompts-words-are-data
public static class PromptTable
{
    public const string GetFunctionName = "get_prompts";
    public const string SetFunctionName = "set_prompt";
    public const string NameField = "name";
    public const string HistoryField = "history";
    public const string WordsField = "words";
    public const string VersionField = "version";
    public const string BecauseField = "because";
    public const string ReadVersionField = "readVersion";

    // Set on an ask a chat made as the person's press starts it, over anything sent, so the version says eve wrote it.
    public const string AskedInChatField = "askedInChat";

    public const string Deploy = "deploy";
    public const string Eve = "eve";

    // An ask a chat makes is kept whole with its JSON, and OwnerPress holds that to 20,000.
    public const int MostCharacters = 15_000;
    public const int MostCharactersOfWhy = 300;

    // A prompt whose words are kept in the table, with the tier it works for and the function that sends it.
    public sealed record Kept(string Kind, string UsedBy, ModelPrompt Prompt);

    // The words in the code are each one's first version and what runs if the table can't be read; changing them here changes nothing once a version is saved.
    public static IReadOnlyList<Kept> All { get; } = [new Kept("Bronze", "embed_turn", TurnSummary.Instruction), .. SilverMaking.Prompts.Select(prompt => new Kept("Silver", ChunkRefining.FunctionName, prompt)),
        .. NodeMaking.SilverPrompts.Select(prompt => new Kept(NodeTiers.SilverNodeTier, NodeMaking.SilverFunctionName, prompt))];

    public static Kept? Named(string name) => All.FirstOrDefault(each => string.Equals(each.Prompt.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    // One saved version: its words, who saved it, when and why.
    public sealed record Version(string PromptId, int Number, DateTimeOffset SavedAt, string SavedBy, string Why, string Words);

    // A prompt's id: its name in lower case, its words joined by hyphens.
    public static string IdOf(ModelPrompt prompt)
        => string.Join('-', new string(prompt.Name.ToLowerInvariant().Select(letter => char.IsLetterOrDigit(letter) ? letter : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private const string Columns = "PromptId, Version, SavedAt, SavedBy, Source, Text";

    // Each prompt's newest version.
    public static string InForceQuery { get; } = $"{EveTables.Prompts} | summarize arg_max(Version, SavedAt, SavedBy, Source, Text) by PromptId | project {Columns}";

    public const int MostVersions = 100;

    // One prompt's versions, newest first.
    public static string HistoryQuery(string promptId)
        => $"{EveTables.Prompts} | where PromptId == {KustoText.Quote(promptId)} | top {MostVersions.ToString(CultureInfo.InvariantCulture)} by Version desc | project {Columns}";

    public static IReadOnlyList<Version> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new Version(row.Text("PromptId") ?? string.Empty, row.Int("Version"), row.Time("SavedAt") ?? default, row.Text("SavedBy") ?? string.Empty, row.Text("Source") ?? string.Empty, row.Text("Text") ?? string.Empty))
            .Where(version => version.PromptId.Length > 0 && version.Words.Length > 0).ToArray();

    // The prompt as a model is sent it: the newest version's words, or the code's where the table holds none.
    public static ModelPrompt InForce(ModelPrompt prompt, IReadOnlyList<Version> versions)
        => versions.FirstOrDefault(version => version.PromptId == IdOf(prompt)) is { } version ? prompt with { Version = version.Number, Words = version.Words, Does = Opening(prompt, version.Words) } : prompt;

    // What it does, by the line its words open with, so a prompt told to do something else says so; one that opens with no short line keeps the line it had.
    private static string Opening(ModelPrompt prompt, string words) => words.Split('\n')[0].Trim() is { Length: >= 10 and <= 90 } line ? line : prompt.Does;

    public const string FromTheCode = "in the code";

    // Which words a turn was chunked by, for its line in Logs; a try looks for the table's.
    public const string ChunkedByVersion = "chunk prompt version";
    public static string ChunkedBy(ModelPrompt prompt) => prompt.Version is { } version ? $"{ChunkedByVersion} {version.ToString(CultureInfo.InvariantCulture)}" : $"chunk prompt {FromTheCode}";

    // Which version of each prompt a job used, for the line it writes to Logs.
    public static string Used(IReadOnlyList<ModelPrompt> prompts, IReadOnlyList<Version> versions)
        => "prompts " + string.Join(", ", prompts.Select(IdOf).Select(id => $"{id} {versions.FirstOrDefault(version => version.PromptId == id)?.Number.ToString(CultureInfo.InvariantCulture) ?? FromTheCode}"));

    private static string Sha256Of(string words) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(words))).ToLowerInvariant();

    // Column order is the table's, because .set-or-append matches by position.
    private static string Rows(IEnumerable<(Kept Kept, Version Version)> rows)
        => $"datatable(PromptId: string, Version: int, SavedAt: datetime, SavedBy: string, Kind: string, Name: string, Purpose: string, Text: string, UsedBy: string, Source: string, Sha256: string, Retired: bool)\n[\n"
            + string.Join(",\n", rows.Select(row => "    " + string.Join(", ", KustoText.Quote(row.Version.PromptId), KustoText.Int(row.Version.Number), KustoText.Time(row.Version.SavedAt), KustoText.Quote(row.Version.SavedBy),
                KustoText.Quote(row.Kept.Kind), KustoText.Quote(row.Kept.Prompt.Name), KustoText.Quote(Opening(row.Kept.Prompt, row.Version.Words)), KustoText.Quote(row.Version.Words), KustoText.Quote(row.Kept.UsedBy), KustoText.Quote(row.Version.Why),
                KustoText.Quote(Sha256Of(row.Version.Words)), "false")))
            + "\n]";

    // Written straight to the table and not through the Event Hub, since a save is read back at once and the next call must use it.
    public static string AppendCommand(Kept kept, Version version) => $".set-or-append {EveTables.Prompts} <|\n{Rows([(kept, version)])}";

    // Each prompt the table does not have, given the code's words as its first version; one it has is never written over.
    public static string SeedCommand { get; } = $".set-or-append {EveTables.Prompts} <|\n"
        + Rows(All.Select(kept => (kept, new Version(IdOf(kept.Prompt), 1, new DateTimeOffset(2026, 12, 29, 6, 0, 0, TimeSpan.Zero), Deploy, "The words eve was built with", kept.Prompt.Words))))
        + $"\n| where PromptId !in (({EveTables.Prompts} | distinct PromptId))";

    // What stops a prompt's new words being saved, in plain words, or null: what its reply is read by must still be asked for, or every reply would be thrown away or misread.
    public static string? Refusal(ModelPrompt prompt, string words)
    {
        if (words.Length == 0)
            return "Not saved: there are no words.";
        if (words.Length > MostCharacters)
            return $"Not saved: a prompt holds at most {MostCharacters:N0} characters, and this has {words.Length:N0}.";
        var missing = prompt.Needs.Where(name => !words.Contains($"\"{name}\"", StringComparison.Ordinal)).Select(name => $"\"{name}\"").ToList();
        missing.AddRange(prompt.NeedsWords.Where(word => !Regex.IsMatch(words, $@"\b{Regex.Escape(word)}\b", RegexOptions.CultureInvariant)));
        return missing.Count == 0 ? null
            : $"Not saved: eve reads the reply by certain words, and this prompt no longer asks for {string.Join(", ", missing)}. Put {(missing.Count == 1 ? "it" : "them")} back where the prompt says how to reply.";
    }

    private static string? TextOf(JsonObject body, string name) => body[name] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static int? NumberOf(JsonObject body, string name) => body[name] is JsonValue value && value.TryGetValue(out int number) ? number : null;

    // set_prompt's next version from the prompt's versions, newest first: new words, or an earlier version's put back; refused with why.
    public static (Version? Version, string? Refusal) Change(JsonObject body, Kept kept, IReadOnlyList<Version> versions, DateTimeOffset now)
    {
        var newest = versions[0];
        string? words = TextOf(body, WordsField)?.Replace("\r\n", "\n", StringComparison.Ordinal);
        int? earlier = NumberOf(body, VersionField);
        if (words is null == earlier is null)
            return (null, $"Not saved: give {WordsField}, the prompt's new words whole, or {VersionField}, the earlier version to put back, and not both.");
        if (NumberOf(body, ReadVersionField) is { } read && read != newest.Number)
            return (null, $"Not saved: {kept.Prompt.Name} was changed since you read it, and is at version {newest.Number} now. Read it again first.");
        if (earlier is not null && versions.All(version => version.Number != earlier))
            return (null, $"Not saved: {kept.Prompt.Name} has no version {earlier}.");
        words ??= versions.First(version => version.Number == earlier).Words;
        if (words == newest.Words)
            return (null, $"Nothing was saved: {kept.Prompt.Name} already says this.");
        if (Refusal(kept.Prompt, words) is { } refusal)
            return (null, refusal);
        string why = TextOf(body, BecauseField) ?? (earlier is null ? string.Empty : $"Version {earlier} put back");
        bool inChat = body[AskedInChatField] is JsonValue flag && flag.TryGetValue(out bool given) && given;
        return (new Version(newest.PromptId, newest.Number + 1, now, inChat ? Eve : TextOf(body, OwnerPress.UserIdField) ?? Eve, why.Length > MostCharactersOfWhy ? why[..MostCharactersOfWhy] : why, words), null);
    }

    private static IReadOnlyList<string> Sentences(string words)
        => words.Split('\n').SelectMany(line => line.Replace(". ", ".\n", StringComparison.Ordinal).Split('\n')).Select(sentence => sentence.Trim()).Where(sentence => sentence.Length > 0).ToArray();

    // What a version changed from the one before it: the sentences that went and those that came.
    public static (IReadOnlyList<string> Out, IReadOnlyList<string> In) Changes(string before, string after)
    {
        var (was, now) = (Sentences(before), Sentences(after));
        return (was.Except(now, StringComparer.Ordinal).ToArray(), now.Except(was, StringComparer.Ordinal).ToArray());
    }

    private static JsonArray Lines(IEnumerable<string> lines) => new(lines.Select(line => (JsonNode?)line).ToArray());

    public static JsonObject Json(Version version) => new()
    {
        ["version"] = version.Number, ["savedAt"] = version.SavedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), ["savedBy"] = version.SavedBy, ["because"] = version.Why,
    };

    // The versions as get_prompts gives them, newest first, each with its words and what it changed.
    public static JsonArray History(IReadOnlyList<Version> versions)
        => new(versions.Select((version, at) =>
        {
            var told = Json(version);
            var (gone, came) = at + 1 < versions.Count ? Changes(versions[at + 1].Words, version.Words) : ([], []);
            (told["words"], told["out"], told["in"]) = (version.Words, Lines(gone), Lines(came));
            return (JsonNode?)told;
        }).ToArray());
}
