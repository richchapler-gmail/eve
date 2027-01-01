using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace maas.Data;

// The prompts that are data: which there are, their order, whether each is in use, its size and its words. Each save is a new row of the Prompts table, one version up, and the newest is what runs.
// decision-a-prompts-words-are-data
public static class PromptTable
{
    public const string GetFunctionName = "get_prompts";
    public const string SetFunctionName = "set_prompt";
    public const string NameField = "name";
    public const string NewNameField = "newName";
    public const string HistoryField = "history";
    public const string WordsField = "words";
    public const string VersionField = "version";
    public const string BecauseField = "because";
    public const string ReadVersionField = "readVersion";

    // The version the person has gone over, which takes the prompt off To Review until another is saved.
    public const string LookedAtField = "lookedAt";

    // Set on an ask a chat made as the person's press starts it, over anything sent, so the version says eve wrote it.
    public const string AskedInChatField = "askedInChat";

    public const string Deploy = "deploy";
    public const string Eve = "eve";

    // An ask a chat makes is kept whole with its JSON, and OwnerPress holds that to 20,000.
    public const int MostCharacters = 15_000;
    public const int MostCharactersOfWhy = 300;

    public const string TierField = "tier";
    public const string PositionField = "position";
    public const string ReadsField = "reads";
    public const string SizeField = "size";
    public const string InUseField = "inUse";

    // Which of the memories so far a prompt is handed.
    public const string EveryMemory = "Every Memory";
    public const string RefusedMemories = "Refused Memories";

    // A tier whose work is done by whichever of its prompts are in use: the job they run on, what Costs calls their calls, the function that sends them, what the code
    // adds beneath each, whether each may name a size of its own, and whether its rows are its list. One whose rows are not has steps the code still names, each with a reply of its own, so its words alone are data.
    public sealed record Tier(string Name, string Group, ModelJob Job, string Caller, string UsedBy, string Adds, bool Sized, bool Iterated = true)
    {
        // Everything its prompts do between them, in one line.
        public string Does { get; init; } = string.Empty;

        // Whether try_prompts runs them over words typed on the page, where nodes stop at Silver.
        public bool Tried { get; init; } = true;

        // Whether the Recall Rule Set draws it yet; the prompts of one it doesn't are read over and tried, and stay off. decision-recall-uses-only-what-the-recall-rule-set-shows
        public bool Drawn { get; init; } = true;

        // Whether a tier whose rows are not its list still has its one prompt turned on and off there.
        public bool Switched { get; init; }

        // What its prompts may be handed, and what the code adds beneath one by that, where the two go together.
        public IReadOnlyList<string> Reads { get; init; } = [EveryMemory, RefusedMemories];
        public Func<string, string>? AddsBy { get; init; }
    }

    public static Tier BronzeChunk { get; } = new("Bronze Chunk", "Bronze", JobModels.Chunk, TurnSummary.Caller, "embed_turn", BronzeSteps.Adds, false)
        { Does = "Breaks each thing said into short memories, and says what kind each one is." };
    public static Tier TinNode { get; } = new("Tin Node", "Tin Node", ThingPrompts.TinNode.Job, TinNaming.Caller, "enrich_prompt", string.Empty, false, Iterated: false)
        { Does = "Will name the things in what you ask while you wait, once it is drawn on the Recall Rule Set.", Tried = false, Drawn = false };
    public static Tier BronzeNode { get; } = new(NodeTiers.BronzeNodeTier, NodeTiers.BronzeNodeTier, ThingPrompts.BronzeNode.Job, BronzeNodeMaking.Caller, "embed_turn", string.Empty, false, Iterated: false)
        { Does = "Finds the things in what you said and how they join, once answered, and nothing reads them yet.", Tried = false, Switched = true };
    public static Tier SilverChunk { get; } = new("Silver Chunk", "Silver", JobModels.WholeSilver, SilverMaking.Caller, ChunkRefining.FunctionName, SilverMaking.Adds, true)
        { Does = "Writes one memory of each matter that stands alone, and checks it against what was said." };

    public static Tier SilverNode { get; } = new(NodeTiers.SilverNodeTier, NodeTiers.SilverNodeTier, JobModels.SilverNodes, NodeMaking.Caller, NodeMaking.SilverFunctionName, string.Empty, false, Iterated: false)
        { Does = "Leaves out the words that name no thing, groups the rest, and says what type of thing each is." };

    public static Tier GoldChunk { get; } = new("Gold Chunk", "Gold", JobModels.WholeGold, GoldMaking.Caller, GoldMaking.ToolName, GoldMaking.Adds(EveryMemory), true)
        { Reads = GoldMaking.AllReads, AddsBy = GoldMaking.Adds, Does = "Joins facts of your own life about one side of one thing, and says them better." };

    public static Tier GoldNode { get; } = new(NodeTiers.GoldNodeTier, NodeTiers.GoldNodeTier, JobModels.WholeGold, NodeMaking.Caller, NodeMaking.GoldFunctionName, string.Empty, false, Iterated: false)
        { Does = "Puts every name for one thing in one node, and gives it the best of them.", Tried = false };

    public static IReadOnlyList<Tier> Tiers { get; } = [BronzeChunk, TinNode, BronzeNode, SilverChunk, SilverNode, GoldChunk, GoldNode];

    // A row written before tiers were named in full holds only its group.
    private static Tier? TierNamed(string name) => Tiers.FirstOrDefault(tier => string.Equals(tier.Name, name.Trim(), StringComparison.OrdinalIgnoreCase) || string.Equals(tier.Group, name.Trim(), StringComparison.OrdinalIgnoreCase));

    // A prompt as the table keeps it: its tier, its place there, lowest first, and whether it is in use. The prompt itself holds the rest.
    public sealed record Kept(Tier Tier, int Position, ModelPrompt Prompt, bool InUse = true)
    {
        // The size its own row names, empty when it runs on its tier's.
        public string Size { get; init; } = string.Empty;

        // When the code's words for it were written, which its first version says.
        public DateTimeOffset Written { get; init; } = new(2026, 12, 29, 6, 0, 0, TimeSpan.Zero);
    }

    // The gap between two built-in prompts' places, so another goes between them with no other moved.
    private const int Gap = 10;
    public const int LastPosition = 1000;

    private static DateTimeOffset ThingsWritten => new(2027, 1, 1, 13, 0, 0, TimeSpan.Zero);

    // The prompts eve was built with, each its row's first version and what runs if the table can't be read; changing one here changes nothing once it is in the table.
    public static IReadOnlyList<Kept> All { get; } = [new Kept(BronzeChunk, Gap, TurnSummary.Instruction),
        new Kept(TinNode, Gap, ThingPrompts.TinNode, false) { Written = ThingsWritten }, new Kept(BronzeNode, Gap, ThingPrompts.BronzeNode, false) { Written = ThingsWritten }, .. SilverMaking.Prompts.Select((prompt, at) => new Kept(SilverChunk, (at + 1) * Gap, prompt)),
        .. NodeMaking.SilverPrompts.Select((prompt, at) => new Kept(SilverNode, (at + 1) * Gap, prompt)), .. GoldMaking.Prompts.Select(each => new Kept(GoldChunk, each.Place, each.Prompt, each.InUse)),
        .. NodeMaking.GoldPrompts.Select((prompt, at) => new Kept(GoldNode, (at + 1) * Gap, prompt))];

    // Every prompt there is, in its tier's order: the table's rows, and any built-in one the table has no row for.
    public static IReadOnlyList<Kept> Standing(IReadOnlyList<Version> versions)
    {
        var rows = versions.GroupBy(version => version.PromptId, StringComparer.Ordinal).Select(same => same.First()).ToList();
        return rows.Select(Of).OfType<Kept>().Concat(All.Where(kept => rows.All(row => row.PromptId != IdOf(kept.Prompt))))
            .OrderBy(kept => Tiers.ToList().IndexOf(kept.Tier)).ThenBy(kept => kept.Position).ThenBy(kept => kept.Prompt.Name, StringComparer.Ordinal)
            .Select(kept => kept with { Prompt = kept.Prompt with { Place = kept.Position } }).ToList();
    }

    public static IReadOnlyList<ModelPrompt> InUse(Tier tier, IReadOnlyList<Version> versions) => Standing(versions).Where(kept => kept.Tier == tier && kept.InUse).Select(kept => kept.Prompt).ToList();

    // One prompt the code asks for, whatever it is called now, with its words in force.
    public static ModelPrompt InForce(ModelPrompt prompt, IReadOnlyList<Version> versions) => Standing(versions).FirstOrDefault(each => IdOf(each.Prompt) == IdOf(prompt))?.Prompt ?? prompt;

    // What the code calls a prompt now, from the name its rows are kept by; one that was added goes by that name itself.
    public static string NameOf(string key) => All.FirstOrDefault(kept => IdOf(kept.Prompt) == IdOf(key))?.Prompt.Name ?? key;

    public static string NoneInUse(Tier tier) => $"No {tier.Name} prompt is in use, so nothing is made.";

    // By what it is called now, or else by the name it was first given, which an older page or chat may still say.
    public static Kept? Named(string name, IReadOnlyList<Version> versions)
    {
        var standing = Standing(versions);
        return standing.FirstOrDefault(each => string.Equals(each.Prompt.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) ?? standing.FirstOrDefault(each => IdOf(each.Prompt) == IdOf(name));
    }

    // A row as the prompt it is, null for one of a tier that doesn't run from the table.
    private static Kept? Of(Version version)
    {
        var built = All.FirstOrDefault(kept => IdOf(kept.Prompt) == version.PromptId);
        if ((TierNamed(version.Tier) ?? built?.Tier) is not { } tier)
            return null;
        var prompt = built?.Prompt ?? new ModelPrompt(version.Name.Length > 0 ? version.Name : version.PromptId, string.Empty, tier.Job, string.Empty) { Caller = tier.Caller, Adds = tier.Adds };
        string reads = version.Reads.Length > 0 ? version.Reads : prompt.Reads;
        return new Kept(tier, version.Position > 0 ? version.Position : built?.Position ?? LastPosition, prompt with
        {
            Name = Called(prompt, version.Name), Key = built?.Prompt.Key ?? (IdOf(prompt.Name) == version.PromptId ? prompt.Name : version.PromptId),
            Version = version.Number, Words = version.Words, Does = Opening(prompt, version.Words), Job = version.Size.Length > 0 ? JobModels.AtSize(version.Size) : prompt.Job,
            Reads = reads, Adds = tier.AddsBy?.Invoke(reads) ?? prompt.Adds,
        }, !version.Off) { Size = version.Size };
    }

    // A row that holds the name it was first given was never renamed, so it goes by the name the code has for it now.
    private static string Called(ModelPrompt prompt, string saved) => saved.Length == 0 || saved == prompt.Key ? prompt.Name : saved;

    // One saved version, whole: its words and settings, who saved it, when and why.
    public sealed record Version(string PromptId, int Number, DateTimeOffset SavedAt, string SavedBy, string Why, string Words)
    {
        public string Name { get; init; } = string.Empty;
        public string Tier { get; init; } = string.Empty;
        public int Position { get; init; }
        public string Reads { get; init; } = string.Empty;
        public string Size { get; init; } = string.Empty;
        public bool Off { get; init; }
    }

    // A prompt's id: the name it was first given in lower case, its words joined by hyphens.
    public static string IdOf(ModelPrompt prompt) => IdOf(prompt.Key);

    public static string IdOf(string name)
        => string.Join('-', new string(name.ToLowerInvariant().Select(letter => char.IsLetterOrDigit(letter) ? letter : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    // Each prompt's newest version.
    public static string InForceQuery { get; } = $"{EveTables.Prompts} | summarize arg_max(Version, *) by PromptId";

    public const int MostVersions = 100;

    // One prompt's versions, newest first.
    public static string HistoryQuery(string promptId)
        => $"{EveTables.Prompts} | where PromptId == {KustoText.Quote(promptId)} | top {MostVersions.ToString(CultureInfo.InvariantCulture)} by Version desc";

    public static IReadOnlyList<Version> Read(IReadOnlyList<KustoRow> rows)
        => rows.Select(row => new Version(row.Text("PromptId") ?? string.Empty, row.Int("Version"), row.Time("SavedAt") ?? default, row.Text("SavedBy") ?? string.Empty, row.Text("Source") ?? string.Empty, row.Text("Text") ?? string.Empty)
            {
                Name = row.Text("Name") ?? string.Empty, Tier = row.Text("Kind") ?? string.Empty, Position = row.Int("Position"), Reads = row.Text("Reads") ?? string.Empty, Size = row.Text("Size") ?? string.Empty, Off = row.Bool("Retired") ?? false,
            })
            .Where(version => version.PromptId.Length > 0 && version.Words.Length > 0).ToArray();

    // What it does, by the line its words open with, without the marks that make that line a heading or bold, so a prompt told to do something else says so; one
    // that opens with no short line keeps the line it had.
    private static string Opening(ModelPrompt prompt, string words) => Regex.Replace(words.Split('\n')[0].Trim(), @"^#{1,6}\s+|\*\*", string.Empty) is { Length: >= 10 and <= 90 } line ? line : prompt.Does;

    public const string FromTheCode = "in the code";

    // Which words a turn was chunked by, for its line in Logs; a try looks for the table's.
    public const string ChunkedByVersion = "chunk prompt version";
    public static string ChunkedBy(ModelPrompt prompt) => prompt.Version is { } version ? $"{ChunkedByVersion} {version.ToString(CultureInfo.InvariantCulture)}" : $"chunk prompt {FromTheCode}";

    // Which version of each prompt a job used, for the line it writes to Logs.
    public static string Used(IReadOnlyList<ModelPrompt> prompts)
        => "prompts " + string.Join(", ", prompts.Select(prompt => $"{prompt.Name} {prompt.Version?.ToString(CultureInfo.InvariantCulture) ?? FromTheCode}"));

    private static string Sha256Of(string words) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(words))).ToLowerInvariant();

    // Column order is the table's, because .set-or-append matches by position.
    private static string Rows(IEnumerable<Version> versions)
        => $"datatable(PromptId: string, Version: int, SavedAt: datetime, SavedBy: string, Kind: string, Name: string, Purpose: string, Text: string, UsedBy: string, Source: string, Sha256: string, Retired: bool, Position: int, Reads: string, Size: string)\n[\n"
            + string.Join(",\n", versions.Select(version => (Version: version, Kept: Of(version)!)).Select(row => "    " + string.Join(", ", KustoText.Quote(row.Version.PromptId), KustoText.Int(row.Version.Number), KustoText.Time(row.Version.SavedAt), KustoText.Quote(row.Version.SavedBy),
                KustoText.Quote(row.Kept.Tier.Name), KustoText.Quote(row.Kept.Prompt.Name), KustoText.Quote(row.Kept.Prompt.Does), KustoText.Quote(row.Version.Words), KustoText.Quote(row.Kept.Tier.UsedBy), KustoText.Quote(row.Version.Why),
                KustoText.Quote(Sha256Of(row.Version.Words)), row.Version.Off ? "true" : "false", KustoText.Int(row.Kept.Position), KustoText.Quote(row.Kept.Prompt.Reads), KustoText.Quote(row.Version.Size))))
            + "\n]";

    // Written straight to the table and not through the Event Hub, since a save is read back at once and the next call must use it.
    public static string AppendCommand(Version version) => $".set-or-append {EveTables.Prompts} <|\n{Rows([version])}";

    private static Version Built(Kept kept, int number, DateTimeOffset at, string why)
        => new(IdOf(kept.Prompt), number, at, Deploy, why, kept.Prompt.Words) { Name = kept.Prompt.Name, Tier = kept.Tier.Name, Position = kept.Position, Reads = kept.Prompt.Reads, Off = !kept.InUse };

    // Each prompt the table does not have, given the code's words as its first version; one it has is never written over.
    public static string SeedCommand { get; } = $".set-or-append {EveTables.Prompts} <|\n"
        + Rows(All.Select(kept => Built(kept, 1, kept.Written, "The words eve was built with")))
        + $"\n| where PromptId !in (({EveTables.Prompts} | distinct PromptId))";

    private static DateTimeOffset GoldsLastTried => new(2026, 12, 31, 10, 0, 0, TimeSpan.Zero);

    // The next version of each that waits to be turned on for the first time, where the code's words for it have changed: nobody has had it in use, so the person turns on the words it was last tried with.
    // One a person ever saved, or turned off, is left as it is. An int and 1 add up to a long, which the table refuses.
    public static string BringUpToDateCommand { get; } = $".set-or-append {EveTables.Prompts} <|\n"
        + Rows(All.Where(kept => !kept.InUse).Select(kept => Built(kept, 0, kept.Written > GoldsLastTried ? kept.Written : GoldsLastTried, "The words eve was last tried with, before it was ever turned on")))
        + $"\n| lookup kind=inner ({EveTables.Prompts} | summarize arg_max(Version, Sha256, Reads), UsedOrSaved = countif(SavedBy != {KustoText.Quote(Deploy)} or not(coalesce(Retired, false))) by PromptId | where UsedOrSaved == 0 | project PromptId, Was = Version, HadSha256 = Sha256, HadReads = Reads) on PromptId"
        + "\n| where Sha256 != HadSha256 or Reads != HadReads"
        + "\n| project PromptId, Version = toint(Was + 1), SavedAt, SavedBy, Kind, Name, Purpose, Text, UsedBy, Source, Sha256, Retired, Position, Reads, Size";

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

    private static bool? FlagOf(JsonObject body, string name) => body[name] is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;

    private static string? OneOf(string? given, IReadOnlyList<string> all) => all.FirstOrDefault(each => string.Equals(each, given, StringComparison.OrdinalIgnoreCase));

    private static Version Saved(JsonObject body, Version version, string why, DateTimeOffset now)
    {
        string says = TextOf(body, BecauseField) ?? why;
        return version with { SavedAt = now, SavedBy = FlagOf(body, AskedInChatField) == true ? Eve : TextOf(body, OwnerPress.UserIdField) ?? Eve, Why = says.Length > MostCharactersOfWhy ? says[..MostCharactersOfWhy] : says };
    }

    // What only a tier whose rows are its list can change of a prompt.
    private static bool GivesSettings(JsonObject body) => new[] { PositionField, ReadsField, SizeField, InUseField }.Any(name => body[name] is not null);

    private static bool OnlySwitched(JsonObject body) => new[] { PositionField, ReadsField, SizeField }.All(name => body[name] is null);

    // The settings given, each on the version, with what was changed in words; or why one of them can't be.
    private static (Version Version, string Did, string? Refusal) WithSettings(JsonObject body, Tier tier, Version version, Kept? was, IReadOnlyList<Version> versions)
    {
        var did = new List<string>();
        if (!tier.Drawn && GivesSettings(body))
            return (version, string.Empty, $"Not saved: {tier.Name} is not drawn on the Recall Rule Set yet, so it stays off and only its words and its name can be changed.");
        if (!tier.Iterated && GivesSettings(body) && !(tier.Switched && OnlySwitched(body)))
            return (version, string.Empty, $"Not saved: {tier.Name}'s prompts each have one place in eve's code, so only their words{(tier.Switched ? ", their names and whether they are in use" : " and their names")} can be changed.");
        if (TextOf(body, NewNameField) is { } called && called != version.Name)
        {
            if (NameRefusal(called, version.PromptId, versions) is { } taken)
                return (version, string.Empty, taken);
            version = version with { Name = called };
            did.Add($"Named {called}");
        }
        if (NumberOf(body, PositionField) is { } position && position != was?.Position)
        {
            if (position is < 1 or > LastPosition)
                return (version, string.Empty, $"Not saved: {PositionField} is a number from 1 to {LastPosition}, and the lowest goes first.");
            version = version with { Position = position };
            did.Add($"Moved to place {position}");
        }
        if (TextOf(body, ReadsField) is { } readsGiven)
        {
            if (OneOf(readsGiven, tier.Reads) is not { } reads)
                return (version, string.Empty, $"Not saved: {ReadsField} is one of {string.Join(", ", tier.Reads)}.");
            if (reads != was?.Prompt.Reads)
                did.Add($"Reads {reads}");
            version = version with { Reads = reads };
        }
        if (TextOf(body, SizeField) is { } sizeGiven)
        {
            if (!tier.Sized)
                return (version, string.Empty, $"Not saved: every {tier.Name} prompt runs on the size chosen for {tier.Job.Name} on Settings, Prompts.");
            if (OneOf(sizeGiven, ModelSizes.All) is not { } size)
                return (version, string.Empty, $"Not saved: {SizeField} is one of {string.Join(", ", ModelSizes.All)}.");
            if (size != was?.Size)
                did.Add($"Runs on {size}");
            version = version with { Size = size };
        }
        if (FlagOf(body, InUseField) is { } inUse)
        {
            if (inUse != was?.InUse)
                did.Add(inUse ? "Turned on" : "Turned off");
            version = version with { Off = !inUse };
        }
        return (version, string.Join(", ", did), null);
    }

    private const int MostCharactersOfName = 40;

    // What stops a prompt being called a name, or null: nothing else may go by it now or have been first given it, since that is what its rows are kept by.
    private static string? NameRefusal(string name, string promptId, IReadOnlyList<Version> versions)
    {
        string id = IdOf(name);
        return id.Length == 0 || name.Length > MostCharactersOfName ? $"Not saved: a prompt needs a short name, at most {MostCharactersOfName} characters, two words as a guide."
            : Standing(versions).FirstOrDefault(kept => IdOf(kept.Prompt) != promptId && (IdOf(kept.Prompt) == id || IdOf(kept.Prompt.Name) == id)) is not { } other ? null
            : IdOf(other.Prompt.Name) == id ? $"Not saved: another prompt is named {other.Prompt.Name}." : $"Not saved: {other.Prompt.Name} was first named {other.Prompt.Key}, and what it did is kept by that.";
    }

    private static readonly IReadOnlyList<string> Asked = [WordsField, VersionField, NewNameField, PositionField, ReadsField, SizeField, InUseField];

    // Whether one ask settles everything another does: new words and an earlier version put back are two answers to one question.
    public static bool Holds(JsonObject ask, JsonObject other)
        => Asked.Where(field => other[field] is not null).All(field => ask[field] is not null || field is WordsField or VersionField && (ask[WordsField] ?? ask[VersionField]) is not null);

    // Two asks a chat made about one prompt as the one that waits: the newer's say wherever both speak, and what only the older asked for beside it. Null when they stay two:
    // one adds the prompt and the other changes it, or the older holds more and was made on another version, so the newer can't vouch for it.
    public static JsonObject? JoinAsks(JsonObject older, JsonObject newer)
    {
        if (older[TierField] is null != newer[TierField] is null)
            return null;
        if (Holds(newer, older))
            return newer;
        if (NumberOf(older, ReadVersionField) != NumberOf(newer, ReadVersionField))
            return null;
        var both = (JsonObject)newer.DeepClone();
        foreach (string field in Asked.Where(field => older[field] is not null && !Holds(newer, new JsonObject { [field] = true })))
            both[field] = older[field]!.DeepClone();
        return both;
    }

    // set_prompt's first version of a prompt eve does not have; refused with why.
    public static (Version? Version, string? Refusal) Add(JsonObject body, IReadOnlyList<Version> versions, DateTimeOffset now)
    {
        string name = TextOf(body, NameField) ?? string.Empty;
        if (TierNamed(TextOf(body, TierField) ?? string.Empty) is not { Iterated: true } tier)
            return (null, $"Not saved: {TierField} is one of {string.Join(", ", Tiers.Where(each => each.Iterated).Select(each => each.Name))}, the tiers whose prompts run from the table.");
        string id = IdOf(name);
        if (body[NewNameField] is not null)
            return (null, $"Not saved: a new prompt is given its name as {NameField}, and {NewNameField} is for one eve has.");
        if (NameRefusal(name, string.Empty, versions) is { } taken)
            return (null, taken);
        string words = (TextOf(body, WordsField) ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (words.Length is 0 or > MostCharacters)
            return (null, words.Length == 0 ? "Not saved: there are no words." : $"Not saved: a prompt holds at most {MostCharacters:N0} characters, and this has {words.Length:N0}.");
        // Last in its tier, unless a place is given.
        int last = Standing(versions).Where(kept => kept.Tier == tier).Select(kept => kept.Position).DefaultIfEmpty(0).Max();
        var (version, _, refusal) = WithSettings(body, tier, new Version(id, 1, now, string.Empty, string.Empty, words) { Name = name, Tier = tier.Name, Position = Math.Min(last + Gap, LastPosition), Reads = EveryMemory }, null, versions);
        return refusal is null ? (Saved(body, version, "Added", now), null) : (null, refusal);
    }

    // set_prompt's next version from the prompt's versions, newest first: new words, an earlier version's put back, or its name, place, size, use or what it reads; refused with why.
    public static (Version? Version, string? Refusal) Change(JsonObject body, Kept kept, IReadOnlyList<Version> versions, DateTimeOffset now, IReadOnlyList<Version>? all = null)
    {
        var newest = versions[0];
        string? words = TextOf(body, WordsField)?.Replace("\r\n", "\n", StringComparison.Ordinal);
        int? earlier = NumberOf(body, VersionField);
        bool settings = GivesSettings(body) || body[NewNameField] is not null;
        if (words is not null && earlier is not null || words is null && earlier is null && !settings)
            return (null, $"Not saved: give {WordsField}, the prompt's new words whole, or {VersionField}, the earlier version to put back, and not both.");
        if (NumberOf(body, ReadVersionField) is { } read && read != newest.Number)
            return (null, $"Not saved: {kept.Prompt.Name} was changed since you read it, and is at version {newest.Number} now. Read it again first.");
        if (earlier is not null && versions.All(version => version.Number != earlier))
            return (null, $"Not saved: {kept.Prompt.Name} has no version {earlier}.");
        words ??= earlier is null ? newest.Words : versions.First(version => version.Number == earlier).Words;
        var (changed, did, wrong) = WithSettings(body, kept.Tier, newest with { Number = newest.Number + 1, Words = words, Name = kept.Prompt.Name, Tier = kept.Tier.Name, Position = kept.Position, Reads = kept.Prompt.Reads }, kept, all ?? versions);
        if (wrong is not null)
            return (null, wrong);
        if (words == newest.Words && did.Length == 0)
            return (null, $"Nothing was saved: {kept.Prompt.Name} already says this.");
        if (words != newest.Words && Refusal(kept.Prompt, words) is { } refusal)
            return (null, refusal);
        return (Saved(body, changed, string.Join(", ", new[] { earlier is null ? string.Empty : $"Version {earlier} put back", did }.Where(part => part.Length > 0)), now), null);
    }

    public static IReadOnlyList<string> Sentences(string words)
        => words.Split('\n').SelectMany(line => line.Replace(". ", ".\n", StringComparison.Ordinal).Split('\n')).Select(sentence => sentence.Trim()).Where(sentence => sentence.Length > 0).ToArray();

    // What a version changed from the one before it: the sentences that went and those that came.
    public static (IReadOnlyList<string> Out, IReadOnlyList<string> In) Changes(string before, string after)
    {
        var (was, now) = (Sentences(before), Sentences(after));
        return (was.Except(now, StringComparer.Ordinal).ToArray(), now.Except(was, StringComparer.Ordinal).ToArray());
    }

    // Every version saved before this had been gone over already, so the first list the person was shown held only what came after it.
    private static readonly DateTimeOffset GoneOverBefore = new(2026, 12, 31, 18, 0, 0, TimeSpan.Zero);

    public const string New = "New";
    public const string Changed = "Changed";

    public static bool LookedAt(Version version, int? lookedAt) => lookedAt is { } last ? version.Number <= last : version.SavedAt < GoneOverBefore;

    // Whether a prompt waits on To Review, as New or Changed, or empty: one in use, or one not drawn yet, whose newest version the person has not marked as looked at.
    public static string Review(Kept kept, Version newest, int? lookedAt)
        => LookedAt(newest, lookedAt) || !kept.InUse && kept.Tier.Drawn ? string.Empty : lookedAt is null && (newest.Number == 1 || !kept.Tier.Drawn) ? New : Changed;

    // What its words say now against the newest version that was looked at, from its versions, newest first; one never looked at has no version to set it against.
    public static JsonObject SinceLookedAt(IReadOnlyList<Version> versions, int? lookedAt)
    {
        var last = versions.FirstOrDefault(version => LookedAt(version, lookedAt));
        var (gone, came) = last is null || versions.Count == 0 ? ([], []) : Changes(last.Words, versions[0].Words);
        return new JsonObject { ["since"] = last?.Number, ["out"] = Lines(gone), ["in"] = Lines(came) };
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
