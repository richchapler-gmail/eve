using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace maas.Data;

// Gold, Distilled Chunks: a model is handed a person's Silver about one subject and writes the atomic facts two or more Bronze chunks in two or more turns support, appended
// to GoldChunks through the Event Hub, a subject's newest distillation its current Gold. decision-gold-chunks-are-distilled-by-subject
public static class ChunkDistilling
{
    public const string FunctionName = "distill_chunks";
    public const string Caller = "distill-chunks";
    public const int MostChunksPerCall = 200;
    public const int MaxTokens = 4000;
    public const string SubjectField = "subject";

    // Every chunking step is concise, faithful, never over-asserting or adding anything new, one fact a chunk.
    public static ModelPrompt Instruction { get; } = new("Distill Chunks", "Boils one subject's memories down to what was said more than once.", JobModels.Distill,
        "You are given numbered statements from one person's past conversations with eve, all about one subject, each marked with who said it: "
        + "the person, eve, or both for a turn's summary. Write the facts two or more statements of one speaker support, "
        + "each as a short atomic sentence: one fact, naming its subject, never he, she, it or that. Split a statement holding two facts into two. "
        + "Say no more than the statements say and add nothing. Prefer a lasting fact to one that ages (a birth date, not an age). Leave out a fact whose date, name or detail no statement gives rather than write 'a certain date' or 'someone'. Where statements "
        + "disagree over time, write how often each holds rather than choosing one. A statement may support more than one fact. Leave out what only "
        + "one statement says. Never join statements of different speakers in one fact: what eve advised stays eve's. Reply with JSON alone: {\"facts\":[{\"fact\":\"...\",\"kind\":\"fact|opinion|plan\",\"statements\":[1,2]}]}") { Caller = Caller, Paused = true };

    // A person's subject to distill next, the first of PicksQuery, so a call with no subject given takes it.
    public static string PickQuery(string userId) => PicksQuery(userId, 1);

    // A person's subjects with Silver rechunked since they were last distilled, said in most turns first, then those never distilled the same way. Rechunked,
    // not ValidFrom, since old Bronze rechunked today is new Silver said long ago; a distilled-through mark counts, so a barren subject is not asked again.
    public static string PicksQuery(string userId, int count)
        => string.Join("\n",
            $"let Golds = {EveTables.GoldChunks} | where UserId == {KustoText.Quote(userId)} and isempty(GoldId) | summarize Distilled = max(Distilled) by Subject = tolower(Subject);",
            $"{ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)} and isnotempty(Subject)",
            "| extend Subject = tolower(Subject)",
            "| join kind=leftouter Golds on Subject",
            "| summarize Fresh = sumif(array_length(TranscriptIds), isnull(Distilled) or Rechunked > Distilled), Facts = count(), Distilled = max(Distilled) by Subject",
            "| where Fresh > 0",
            "| extend NeverDistilled = isnull(Distilled)",
            "| order by NeverDistilled asc, Fresh desc, Facts desc",
            $"| take {Math.Max(1, count).ToString(CultureInfo.InvariantCulture)}",
            "| project Subject");

    // The person's current Silver about the subject, by the subject Re-Chunk gave it or by its words, newest kept when there are more than a call reads.
    public static string SilverQuery(string userId, string subject)
        => string.Join("\n",
            $"{ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk)",
            $"| where Subject =~ {KustoText.Quote(subject.Trim())} or Chunk has {KustoText.Quote(subject.Trim())}",
            $"| top {MostChunksPerCall.ToString(CultureInfo.InvariantCulture)} by ValidFrom desc",
            "| order by ValidFrom asc",
            "| project SilverId, Kind, Chunk, ValidFrom, BronzeKeys, TranscriptIds");

    // A Gold fact stands for two or more Bronze chunks; one behind a single chunk only copied it.
    public const int FewestBehind = 2;

    // And for two or more turns: two chunks of one turn are one saying split, and build talk using a dog as its example reached the dog's Gold that way.
    // decision-a-gold-fact-was-said-in-two-or-more-turns
    public const int FewestTurns = 2;
    public const string OneTurn = "was said in one turn only";

    // Two kinds stand until the older is retired: a married Gold's newest version by its id, whatever its subject was called before, and a distilled one by its subject's newest
    // distillation, whose id is worked out from its words. Either is gone once its id's newest row ends it; a distilled-through mark is no Gold.
    public static string CurrentQuery
        => string.Join("\n",
            $"{EveTables.GoldChunks} | where isnotempty(Chunk) | extend Married = isnotempty(GoldId), Apart = iff(isempty(GoldId), Subject, '')",
            $"| join kind=inner ({EveTables.GoldChunks} | where isnotempty(Chunk) | summarize Distilled = max(Distilled) by UserId, Apart = iff(isempty(GoldId), Subject, ''), GoldId) on UserId, Apart, GoldId, Distilled",
            "| extend GoldId = iff(isempty(GoldId), hash_sha256(strcat(Subject, '|', Chunk)), GoldId)",
            $"| join kind=leftanti ({EveTables.GoldChunks} | where isnotempty(GoldId) | summarize arg_max(Distilled, IsCurrent) by UserId, GoldId | where IsCurrent == false) on UserId, GoldId");

    // The same fact found under two subjects is a Gold row for each, so whoever lists Gold keeps one, the one the most turns said: first where the words are
    // the same but for case, marks and articles, then where the same last turn told it again with who is named before it, never one name for another's.
    // decision-a-gold-fact-is-shown-once
    public static string OncePerFact(string also = "")
        => string.Join("\n",
            $"| extend Behind = array_length(TranscriptIds), Speaker = tostring(split(tostring(ChunkKeys[0]), '|')[1]), Said = {PlainWords("Chunk")}",
            $"| summarize arg_max(Behind, *) by UserId, Speaker, Said{also}",
            $"| extend Named = extract(@\"{NamedFirst}\", 1, Chunk), Told = {PlainWords($"replace_regex(Chunk, @\"{NamedFirst}\", \"\")")}",
            $"| summarize arg_max(Behind, *) by UserId, LastSaid, Told, Named{also}",
            $"| order by UserId asc, LastSaid asc, Told asc{also}{(also.Length > 0 ? " asc" : string.Empty)}, Named desc",
            $"| extend ToldBefore = Named == \"\" and prev(UserId) == UserId and prev(LastSaid) == LastSaid and prev(Told) == Told{(also.Length > 0 ? $" and prev({also.Trim(',', ' ')}) == {also.Trim(',', ' ')}" : string.Empty)}",
            "| where not(ToldBefore)");

    private const string NamedFirst = "^(\\p{Lu}\\w+ \\p{Lu}\\w+)(?:['\u2019]s| says| said)(?: that)? ";

    private static string PlainWords(string text)
        => $"trim(\" \", replace_regex(replace_regex(tolower({text}), @\"['\u2019]s\\b|\\b(the|a|an)\\b\", \"\"), @\"[^\\p{{L}}\\p{{N}}]+\", \" \"))";

    // A statement is a Bronze chunk, or a Silver fact carrying its SilverId and the Bronze and turns behind it, its speaker read from those Bronze keys.
    public sealed record Statement(string TranscriptId, string Author, int Position, string Kind, string Chunk, DateTime Created,
        string SilverId = "", IReadOnlyList<string>? Bronze = null, IReadOnlyList<string>? Turns = null)
    {
        public string Key => $"{TranscriptId}|{Author}|{Position.ToString(CultureInfo.InvariantCulture)}";

        public IReadOnlyList<string> BronzeKeys => Bronze ?? [Key];

        public IReadOnlyList<string> TranscriptIds => Turns ?? [TranscriptId];

        public static Statement FromSilver(string silverId, string kind, string chunk, DateTime said, IReadOnlyList<string> bronzeKeys, IReadOnlyList<string> transcriptIds)
        {
            string author = bronzeKeys.Select(key => key.Split('|')).Where(parts => parts.Length == 3).Select(parts => parts[1]).FirstOrDefault() ?? TranscriptLanes.UserSummaryAuthor;
            return new Statement(transcriptIds.FirstOrDefault() ?? string.Empty, author, 0, kind, chunk, said, silverId, bronzeKeys, transcriptIds);
        }
    }

    public sealed record Distillate(string Fact, string Kind, IReadOnlyList<int> Statements);

    // The facts the model wrote that never reach Gold, a placeholder where their detail was, talk of eve's own build or, given the statements, one turn
    // behind it, each with its reason, so distill_chunks says so.
    public static IReadOnlyList<(string Fact, string Reason)> LeftOut(IReadOnlyList<Distillate> distillates, string subject = "", IReadOnlyList<Statement>? statements = null)
        => distillates.Select(distillate => (distillate.Fact, Reason: Refused(distillate.Fact, subject) is { Length: > 0 } refused ? refused
                : statements is not null && Turns(Behind(distillate, statements)) < FewestTurns ? OneTurn : string.Empty))
            .Where(left => left.Reason.Length > 0).ToList();

    static IReadOnlyList<Statement> Behind(Distillate distillate, IReadOnlyList<Statement> statements)
        => distillate.Statements.Where(number => number <= statements.Count).Select(number => statements[number - 1]).ToList();

    static int Turns(IReadOnlyList<Statement> behind)
        => behind.SelectMany(statement => statement.TranscriptIds).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Count();

    // Why a fact may not be Gold about the subject, or empty when it may.
    public static string Refused(string fact, string subject)
        => ChunkRechunking.PlaceholderIn(fact) is { Length: > 0 } placeholder ? $"{ChunkRechunking.Placeholder}: {placeholder}"
            : ChunkRechunking.BuildTermIn(fact, subject) is { Length: > 0 } term ? $"{ChunkRechunking.AboutEve}: {term}"
            : string.Empty;

    // The Silver a distillation may read: a fact made before Re-Chunk's gate on eve's own build, talking of it with the subject as its example, is left out.
    public static IReadOnlyList<Statement> AboutTheSubject(IReadOnlyList<Statement> statements, string subject)
        => statements.Where(statement => ChunkRechunking.BuildTermIn(statement.Chunk, subject).Length == 0).ToList();

    public static string Prompt(string subject, IReadOnlyList<Statement> statements)
    {
        var text = new StringBuilder($"Subject: {subject.Trim()}\n");
        for (int index = 0; index < statements.Count; index++)
            text.Append(CultureInfo.InvariantCulture, $"{index + 1}. [{Speaker(statements[index].Author)}, {statements[index].Kind}] {statements[index].Chunk.Trim()}\n");
        return text.ToString();
    }

    // Whose words a chunk reads, as the Chunks page's Who names them: eve's summary is eve's, a turn's summary both sides', anything else the person's.
    public static string Speaker(string author) => author switch
    {
        TranscriptLanes.EveSummaryAuthor => "eve",
        TranscriptLanes.TurnSummaryAuthor => "both",
        _ => "person",
    };

    // The model's JSON, read from its first brace to its last so a stray word around it does not lose the answer.
    public static IReadOnlyList<Distillate> Parse(string response)
    {
        var distillates = new List<Distillate>();
        foreach (var item in Facts(response))
        {
            string fact = Text(item["fact"]);
            if (fact.Length > 0)
                distillates.Add(new Distillate(fact, Text(item["kind"]), Numbers(item["statements"])));
        }
        return distillates;
    }

    // The facts array of a chunking model's JSON, shared by Re-Chunk and Distill so both read a reply the same way.
    internal static IReadOnlyList<JsonObject> Facts(string response) => FactList(response)?.OfType<JsonObject>().ToList() ?? [];

    // The facts list of a reply whose JSON closes, or null when it was cut off or is no JSON.
    internal static JsonArray? FactList(string response) => Whole(response)?["facts"] as JsonArray;

    // Another list of the same reply, by its name, empty when the reply gives none.
    internal static IReadOnlyList<JsonObject> List(string response, string name) => (Whole(response)?[name] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    internal static JsonObject? Whole(string response)
    {
        int start = response.IndexOf('{');
        int end = response.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;
        try { return NamedOnce(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(response[start..(end + 1)])) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    // A model now and then writes one name twice in a reply, which a JsonObject refuses only once it is read, and the whole run fails with it: two lists
    // of one name are one list, so nothing the reply says is lost, and of anything else the last stands.
    private static JsonNode? NamedOnce(System.Text.Json.JsonElement element)
    {
        if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
            return new JsonArray(element.EnumerateArray().Select(NamedOnce).ToArray());
        if (element.ValueKind != System.Text.Json.JsonValueKind.Object)
            return JsonValue.Create(element);
        var whole = new JsonObject();
        foreach (var named in element.EnumerateObject())
            whole[named.Name] = named.Value.ValueKind == System.Text.Json.JsonValueKind.Array && whole[named.Name] is JsonArray earlier
                ? new JsonArray(earlier.Select(item => item?.DeepClone()).Concat(named.Value.EnumerateArray().Select(NamedOnce)).ToArray())
                : NamedOnce(named.Value);
        return whole;
    }

    internal static IReadOnlyList<int> Numbers(JsonNode? node)
        => (node as JsonArray ?? new JsonArray()).Select(number => number is JsonValue value && value.TryGetValue(out int n) ? n : 0).Where(n => n > 0).Distinct().ToList();

    internal static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : string.Empty;

    public sealed record GoldRow(string UserId, string Subject, string Chunk, string Kind, long Count, DateTime FirstSaid, DateTime LastSaid,
        IReadOnlyList<string> TranscriptIds, IReadOnlyList<string> ChunkKeys, string Model, DateTime Distilled, IReadOnlyList<string> SilverIds)
    {
        // A married Gold's own id, which every version of it shares, and every other Gold behind it; a distilled one has neither.
        public string GoldId { get; init; } = string.Empty;
        public IReadOnlyList<string> GoldIds { get; init; } = [];

        // False on the row that ends a Gold married into another.
        public bool IsCurrent { get; init; } = true;

        // What is told of the subject, such as its looks; the two are what a married Gold is known by. A distilled one has none.
        public string Topic { get; init; } = string.Empty;
    }

    // The row a distillation that made no fact leaves, a Gold row of no words, so the subject waits for new Silver instead of taking a place in every run.
    // It names the turns it read, so a purge of them takes it too. decision-a-barren-subject-waits-for-new-silver
    public static GoldRow DistilledThrough(string userId, string subject, IReadOnlyList<Statement> statements, DateTime distilled, string model)
        => new(userId, subject.Trim().ToLowerInvariant(), string.Empty, string.Empty, 0, distilled, distilled,
            statements.SelectMany(statement => statement.TranscriptIds).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToList(), [], model, distilled, []);

    // Each fact two or more Bronze chunks of one speaker in two or more turns stand behind, through the statements it cites, one row a fact; a statement may stand behind
    // several facts, since a compound one is split; a fact the model joined across speakers is dropped, so eve's advice is never the person's, and so is one
    // standing on a placeholder, which says nothing.
    public static IReadOnlyList<GoldRow> Rows(string userId, string subject, IReadOnlyList<Statement> statements, IReadOnlyList<Distillate> distillates, DateTime distilled, string model)
        => Distill(userId, subject, statements, distillates, distilled, model).Select(gold => gold.Row).ToList();

    // A Gold row beside the Silver facts it cites, so distill_chunks lists what each fact was made from and never a neighbour sharing one Bronze chunk.
    public sealed record Distilled(GoldRow Row, IReadOnlyList<Statement> Silver);

    public static IReadOnlyList<Distilled> Distill(string userId, string subject, IReadOnlyList<Statement> statements, IReadOnlyList<Distillate> distillates, DateTime distilled, string model)
    {
        var rows = new List<Distilled>();
        foreach (var distillate in distillates)
        {
            var behind = Behind(distillate, statements);
            var bronze = behind.SelectMany(statement => statement.BronzeKeys).Distinct(StringComparer.Ordinal).ToList();
            if (bronze.Count < FewestBehind || Turns(behind) < FewestTurns || behind.Select(statement => Speaker(statement.Author)).Distinct().Count() > 1 || Refused(distillate.Fact, subject).Length > 0)
                continue;
            var silver = behind.Where(statement => statement.SilverId.Length > 0).Distinct().ToList();
            string kind = distillate.Kind.Length > 0 ? distillate.Kind : behind[^1].Kind;
            rows.Add(new Distilled(new GoldRow(userId, subject.Trim().ToLowerInvariant(), distillate.Fact, kind, bronze.Count, behind.Min(statement => statement.Created),
                behind.Max(statement => statement.Created), behind.SelectMany(statement => statement.TranscriptIds).Distinct(StringComparer.Ordinal).ToList(),
                bronze, model, distilled, silver.Select(statement => statement.SilverId).Distinct(StringComparer.Ordinal).ToList()), silver));
        }
        return rows;
    }
}
