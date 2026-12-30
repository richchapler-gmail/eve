using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Data;

// Silver, Re-Chunk: a model reads each Bronze chunk beside its own turn and the turns around it, Silver Padding, and rewrites it to stand alone, its subject named and
// only a detail those turns hold added; a row that fails a gate is quarantined with its reason. decision-silver-is-a-bronze-chunk-made-to-stand-alone
public static class ChunkRechunking
{
    public const string FunctionName = "rechunk_chunks";
    public const string Caller = "rechunk-chunks";
    public const int MostChunksPerCall = 40;
    // Silver Padding's defaults, the turns read before and after a chunk's own when none is saved.
    public const int TurnsBefore = 2;
    public const int TurnsAfter = 0;
    public const int MostCharactersPerTurn = 600;
    // A chunk's own turn is shown longer than its neighbours, since it is what the chunk is checked against.
    public const int MostCharactersOfOwnTurn = 2000;
    // Forty chunks can make forty facts at about 165 tokens each and as many points at about 50; a reply cut off is worth nothing.
    public const int MaxTokens = 10000;

    // Whole turns are read at a time, oldest first, as many as fit MostChunksPerCall and one at least, since the read-through mark can only stand between turns.
    public const int MostTurnsPerCall = 6;

    // The row that says how far a person's Bronze has been read, since a chunk worth nothing alone leaves no Silver row to show it was read.
    // Give it the next number when chunks already read must be read again: nobody holds the new mark, so each run reads on from the first Bronze.
    // decision-bronze-is-read-again-by-giving-the-read-through-mark-a-new-number
    public const string ReadThroughId = ReadThroughPrefix + "-2";

    // Every reading's mark starts with this, so an earlier one is never taken for a fact.
    public const string ReadThroughPrefix = "read-through";

    // Every chunking step is concise, faithful, never over-asserting or adding anything new, one fact a chunk.
    public static ModelPrompt Instruction { get; } = new("Re-Chunk", "Rewrites each short memory so it makes sense alone.", JobModels.Rechunk,
        "You are given numbered chunks from one person's conversations with eve, under the turn each was made from: the turns said before it and, "
        + "where given, after it, its own words, then its chunks, each marked with who said it (the person, eve, or both for a turn's summary), its kind "
        + "and the day it was said. Rewrite each chunk worth keeping "
        + "as one short sentence that stands alone: name its subject in full, never he, she, it, they or that, using the turns around it to tell who "
        + "or what is meant; add a date, number or name only when those turns say it, and leave out a fact whose date, name or detail is missing rather than write 'a certain date' or 'someone'; say nothing stronger than was said and add nothing else. "
        + "One fact a sentence: split a chunk holding two. Leave out a chunk worth nothing on its own, such as a greeting, an okay or a passing remark. "
        + "Check each chunk against its turn's own words before writing any fact. First, under points, list each chunk whose words in its turn point at "
        + "something, such as them, it, that, this or the previous thing, or only quote or suppose something: the chunk's number, those words copied from the turn, and what they "
        + "mean, read from the turns before it and from eve's answer, which shows what she took them to mean. A chunk is wrong when it says something "
        + "else than that: it took them for the wrong thing, or it gives as someone's own words or wish what they only quoted, supposed, or said was a "
        + "mistake. List every wrong chunk under wrong with what was truly meant as its fact, one whole sentence written by these same rules, and write no "
        + "other fact from it; when the turns do not show what was meant, it is not wrong. A question, an answer offered to one, a statement put to someone to judge "
        + "or a score is not wrong when its turn holds it, whether or not it is true. A chunk is not wrong for being short, vague or worded differently, nor "
        + "for words you cannot see, since a long turn is cut off at '...'; when unsure, it is not wrong. "
        + "Where chunks say the same fact, write it once and list them all; where they disagree, write each as its own fact. Never join chunks of "
        + "different speakers. Facts already known may be listed first, for finding repeats alone: they are no evidence of what a chunk means. When a chunk says the "
        + "same thing about the same thing as a known fact, in whatever words, write its fact as always and give that known fact's number under known; when it adds to a "
        + "known fact, disagrees with it, or differs in a number, a name, a date, a color, the things it lists or which one thing it is about, leave known out. A chunk about how eve herself is built or works that only uses a person, animal or thing as its example is about eve, "
        + "never about the example. Give each fact its subject, the one person, animal, place or thing it is about, by its plainest name, in the same words its sentence uses for it, and say whether "
        + "it is lasting or true only when it was said. Reply with JSON alone: "
        + "{\"points\":[{\"chunk\":3,\"words\":\"...\",\"means\":\"...\"}],\"wrong\":[{\"chunk\":3,\"subject\":\"...\",\"fact\":\"...\",\"kind\":\"fact|opinion|plan\"}],"
        + "\"facts\":[{\"subject\":\"...\",\"fact\":\"...\",\"kind\":\"fact|opinion|plan\",\"lasting\":true,\"chunks\":[1,2],\"known\":4}]}")
    {
        Caller = Caller, Paused = true,
        Also = ["Finds the ones that say something other than what was meant.", "Joins the ones that say the same thing.", "Matches them to what is already known.", "Says whether each will last."],
    };

    public sealed record PriorTurn(string Prompt, string Response, DateTime Said, string ExchangeId = "");

    // When a chunk's own turn was said, and which exchange it is, by which its own words are found among the turns read.
    public sealed record OwnTurn(DateTime Said, string ExchangeId = "");

    public sealed record Bronze(string TranscriptId, string Author, int Position, string Kind, string Chunk, DateTime Created, IReadOnlyList<PriorTurn> Before)
    {
        // The turns said after the chunk's own, read only when Silver Padding After is above zero.
        public IReadOnlyList<PriorTurn> After { get; init; } = [];

        // The turn the chunk was made from, or null when Transcripts no longer holds it.
        public PriorTurn? Own { get; init; }

        public string Key => $"{TranscriptId}|{Author}|{Position.ToString(CultureInfo.InvariantCulture)}";
    }

    public sealed record Refinement(string Subject, string Fact, string Kind, bool Lasting, IReadOnlyList<int> Chunks)
    {
        // The number of the known fact the reply says this one repeats, or 0.
        public int Known { get; init; }
    }

    // A chunk a reply calls wrong, by its number, with what it says was meant.
    public sealed record Misreading(int Chunk, string Subject, string Meant, string Kind)
    {
        // Only a chunk whose turn shows another meaning is misread: one called wrong with nothing meant, or with its own words again, is true nearly every time.
        // decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall
        public bool Of(string chunk) => Meant.Length > 0 && Said(Meant) != Said(chunk);
    }

    // A Silver fact's versions share its SilverId; the newest Rechunked is current, and ValidTo ends a version a later fact replaced.
    public sealed record SilverRow(string UserId, string SilverId, string Subject, string Chunk, string Kind, bool Lasting, long Count,
        IReadOnlyList<string> BronzeKeys, IReadOnlyList<string> TranscriptIds, DateTime ValidFrom, DateTime? ValidTo, bool IsCurrent, string Model, DateTime Rechunked)
    {
        // What a misread chunk truly meant. Recall finds other Silver through its Bronze and leaves a misread chunk out, so a mend carries a vector of its own.
        // decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Mended { get; init; }

        public IReadOnlyList<double>? Embedding { get; init; }
    }

    public sealed record Quarantined(string UserId, string Subject, string Chunk, IReadOnlyList<string> BronzeKeys, IReadOnlyList<string> TranscriptIds, string Reason, DateTime Rechunked);

    // What one call made: the Silver rows, what failed a gate, and the Bronze no fact cited, worth nothing alone and so never Silver.
    public sealed record Outcome(IReadOnlyList<SilverRow> Rows, IReadOnlyList<Quarantined> Quarantine, IReadOnlyList<string> Passed);

    public const string NoSubject = "names no subject";
    public const string NoBronze = "has no Bronze chunk behind it";
    public const string MixedSpeakers = "joins different speakers";
    public const string SubjectUnnamed = "does not name its subject in its words";
    public const string MoreThanOneFact = "holds more than one sentence";
    public const string Placeholder = "says a placeholder where its detail was";
    public const string AboutEve = "talks about eve's own build, not its subject";

    public const string NothingSaid = "says nothing of its subject";

    // Not a gate's refusal but a Bronze chunk found wrong: its quarantine row holds the chunk's own words and key, and recall leaves that chunk out.
    // decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall
    public const string Misread = "is not what its turn said";

    // Written when a chunk once found misread is read again and is not: a chunk's newest reading is the one recall and Silver go by.
    public const string BorneOut = "is what its turn said, read again";

    // The person's misread chunks by their newest reading, each Bronze key with the chunk's words, and the chunks that are a model talking to itself, which no reading bears out.
    public static string MisreadRows(string userId)
        => $"union ({EveTables.SilverQuarantine} | where UserId == {KustoText.Quote(userId)} | {NewestReadings} | where Reason == {KustoText.Quote(Misread)}),"
            + $" ({EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and {Chunks.TalksToItself("Chunk")} | distinct Key = strcat(TranscriptId, '|', Author, '|', tostring(Position)), ChunkText = trim(@'\\s+', Chunk))";

    // Everyone's chunks whose newest reading bears them out.
    public static string BorneOutRows => $"{EveTables.SilverQuarantine} | {NewestReadings} | where Reason == {KustoText.Quote(BorneOut)}";

    private static string NewestReadings
        => $"where Reason in ({KustoText.Quote(Misread)}, {KustoText.Quote(BorneOut)})"
            + " | mv-expand Key = BronzeKeys to typeof(string) | project UserId, Key, ChunkText = Chunk, Reason, Rechunked"
            + " | summarize arg_max(Rechunked, Reason) by UserId, Key, ChunkText";

    // Words a model writes when the detail was lost, so a fact holding one says nothing: "Blu was born on a certain date" reached Gold.
    public static readonly IReadOnlyList<string> PlaceholderWords =
        ["a certain", "a specific", "a particular", "someone", "somebody", "something", "somewhere", "sometime", "some point", "unspecified", "unnamed"];

    // The first placeholder a fact holds, matched as whole words, or empty when it says its detail.
    public static string PlaceholderIn(string fact)
    {
        string words = " " + string.Join(' ', Words(fact).Split(' ').Select(word => word.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')'))) + " ";
        return PlaceholderWords.FirstOrDefault(placeholder => words.Contains(" " + placeholder + " ", StringComparison.Ordinal)) ?? string.Empty;
    }

    // Terms of eve's own build, matched with their capitals: "Re-Chunk turns \"she's a beagle\" into \"Rex is a beagle\"" became a Silver fact about the
    // dog, so a fact naming one is about eve unless its subject is eve or the term itself, and "a gold collar" is no tier.
    public static readonly IReadOnlyList<string> BuildTerms =
        ["Bronze", "Silver", "Gold", "Re-Chunk", "Packed Prompt", "medallion"];

    // The first build term a fact holds, matched as whole words with their capitals, or empty when it is about eve or the term is its subject.
    public static string BuildTermIn(string fact, string subject)
    {
        string about = Subject(subject);
        if (about == "eve")
            return string.Empty;
        string words = " " + string.Join(' ', fact.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')'))) + " ";
        return BuildTerms.FirstOrDefault(term => term.ToLowerInvariant() != about && words.Contains(" " + term + " ", StringComparison.Ordinal)) ?? string.Empty;
    }

    // The person's Bronze written after their read-through mark, each chunk as recall reads it, its latest write, in whole turns, oldest first; with a
    // subject, the chunks naming it in the turns that name it most, read-through mark or not. A joke is never read, so neither Silver nor Gold is made of one.
    public static string BronzeQuery(string userId, string subject = "", int batches = 1)
        => subject.Trim().Length == 0 ? string.Join("\n",
            $"let Since = coalesce(toscalar({EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId == '{ReadThroughId}' | summarize max(ValidFrom)), datetime(1900-01-01));",
            $"let Latest = {EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) and not({Chunks.TalksToItself("Chunk")}) | extend Written = ingestion_time()",
            "  | summarize arg_max(Written, Chunk, Kind, Created) by TranscriptId, Author, Position",
            $"  | where Created > Since and Kind != {KustoText.Quote(ChunkKinds.Joke)};",
            "let Turns = Latest | summarize Held = count() by Created | order by Created asc | extend Through = row_cumsum(Held)",
            $"  | where Through <= {(MostChunksPerCall * batches).ToString(CultureInfo.InvariantCulture)} or Through == Held | take {(MostTurnsPerCall * batches).ToString(CultureInfo.InvariantCulture)} | project Created;",
            "Latest | where Created in (Turns)",
            "| order by Created asc, TranscriptId asc, Author asc, Position asc",
            "| project TranscriptId, Author, Position, Kind, Chunk, Created")
        : string.Join("\n",
            $"let Latest = {EveTables.Chunks} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk) and not({Chunks.TalksToItself("Chunk")}) | extend Written = ingestion_time()",
            "  | summarize arg_max(Written, Chunk, Kind, Created) by TranscriptId, Author, Position",
            $"  | where Chunk has {KustoText.Quote(subject.Trim())} and Kind != {KustoText.Quote(ChunkKinds.Joke)};",
            // top sorts by one column only, so two are ordered and then taken.
            $"let Turns = Latest | summarize Naming = count() by Created | order by Naming desc, Created desc | take {MostTurnsPerCall.ToString(CultureInfo.InvariantCulture)} | project Created;",
            // A subject's turns can hold sixty chunks naming it, more than one reply has room to answer, so a call reads MostChunksPerCall of them.
            "Latest | where Created in (Turns)",
            $"| top {MostChunksPerCall.ToString(CultureInfo.InvariantCulture)} by Created desc",
            "| order by Created asc, TranscriptId asc, Author asc, Position asc",
            "| project TranscriptId, Author, Position, Kind, Chunk, Created");

    // Each chunk's own turn and when it was said, Row own, and the person's exchanges from `before` ahead of the earliest through `after` past the
    // latest, Row turn.
    public static string TurnsQuery(string userId, IReadOnlyList<string> transcriptIds, int before = TurnsBefore, int after = TurnsAfter)
        => string.Join("\n", new[] {
            $"let Own = {EveTables.Transcripts} | where TranscriptId in ({string.Join(", ", transcriptIds.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))}) | summarize At = min(Timestamp), ExchangeId = take_any(ExchangeId) by TranscriptId;",
            "let Earliest = toscalar(Own | summarize min(At));",
            "let Newest = toscalar(Own | summarize max(At));",
            $"let Exchanges = {EveTables.Transcripts} | where Role == '{TranscriptRoles.Exchange}' and {TranscriptUser.Is(KustoText.Quote(userId))}",
            "  | summarize arg_min(Timestamp, Prompt, Response) by ExchangeId;",
            "union (Own | project Row = 'own', TranscriptId, ExchangeId, Timestamp = At, Prompt = '', Response = ''),",
            // A leg of no turns is left out rather than asked for as top 0.
            before > 0 ? $"  (Exchanges | where Timestamp < Earliest | top {before.ToString(CultureInfo.InvariantCulture)} by Timestamp desc | project Row = 'turn', TranscriptId = '', ExchangeId, Timestamp, Prompt, Response)," : "",
            after > 0 ? $"  (Exchanges | where Timestamp > Newest | top {after.ToString(CultureInfo.InvariantCulture)} by Timestamp asc | project Row = 'turn', TranscriptId = '', ExchangeId, Timestamp, Prompt, Response)," : "",
            // A chunk's own exchange is asked for by name, since its row can stand a moment outside the range its transcript gives.
            // Read a minute past the newest too, since the answer that replaces a turn's comes after it.
            $"  (Exchanges | where Timestamp between (Earliest .. Newest + {ReplacedTurns.WithinSeconds.ToString(CultureInfo.InvariantCulture)}s) or ExchangeId in ((Own | project ExchangeId)) | project Row = 'turn', TranscriptId = '', ExchangeId, Timestamp, Prompt, Response)",
        }.Where(line => line.Length > 0));

    // Each Silver fact's current version, its newest Rechunked, for the ids a call made, so Revise can reopen what Silver already holds.
    public static string CurrentQuery(string userId, IReadOnlyList<string> silverIds)
        => string.Join("\n",
            $"{EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId in ({string.Join(", ", silverIds.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))})",
            $"| summarize arg_max(Rechunked, *) by SilverId | where {NotEnded}",
            "| project SilverId, Subject, Chunk, Kind, Lasting, BronzeKeys, TranscriptIds, ValidFrom, Model, Rechunked, Mended = coalesce(array_length(Embedding), 0) > 0");

    // The person's current Silver this call read again: it stands on a chunk the call read, and every chunk behind it was found misread, now or before, or
    // stands behind a fact the call made. Without the first part each call that found a misread chunk would end every mend made before it.
    public static string StandingOnQuery(string userId, IReadOnlyList<string> read, IReadOnlyList<string> answered)
        => string.Join("\n",
            $"let Read = {Keys(read)};",
            $"let Before = toscalar({MisreadRows(userId)} | summarize make_set(Key));",
            $"let Answered = set_union(coalesce(Before, dynamic([])), {Keys(answered)});",
            $"{CurrentRows} | where UserId == {KustoText.Quote(userId)}",
            "| where array_length(set_intersect(BronzeKeys, Read)) > 0 and array_length(set_difference(BronzeKeys, Answered)) == 0",
            "| project SilverId, Subject, Chunk, Kind, Lasting, BronzeKeys, TranscriptIds, ValidFrom, Model, Rechunked");

    private static string Keys(IEnumerable<string> keys) => $"dynamic([{string.Join(", ", keys.Distinct(StringComparer.Ordinal).Select(KustoText.Quote))}])";

    // The chunks found misread before that this call read again and did not find so, each to be written as borne out.
    public static IReadOnlyList<Quarantined> BorneOutOf(string userId, IReadOnlyList<Bronze> chunks, IReadOnlyCollection<string> misreadBefore, IReadOnlyCollection<string> misreadNow, DateTime rechunked)
        => chunks.Where(chunk => misreadBefore.Contains(chunk.Key) && !misreadNow.Contains(chunk.Key))
            .Select(chunk => new Quarantined(userId, string.Empty, chunk.Chunk.Trim(), [chunk.Key], [chunk.TranscriptId], BorneOut, rechunked)).ToList();

    // Silver this call read again is ended by a newer version of its row, kept as history, unless the call made the fact again.
    public static IReadOnlyList<SilverRow> Ended(IReadOnlyList<SilverRow> standing, IReadOnlyList<SilverRow> made, DateTime rechunked)
        => standing.Where(held => !made.Any(row => row.SilverId == held.SilverId))
            .Select(held => held with { Count = held.BronzeKeys.Count, ValidTo = rechunked, IsCurrent = false, Rechunked = rechunked }).ToList();

    // Each chunk given its own turn and the turns said around it, `before` ahead and `after` past, so the model can tell who or what a pronoun means.
    public static IReadOnlyList<Bronze> WithTurnsAround(IReadOnlyList<Bronze> chunks, IReadOnlyDictionary<string, OwnTurn> ownTurn, IReadOnlyList<PriorTurn> turns,
        int before = TurnsBefore, int after = TurnsAfter)
        => chunks.Select(chunk =>
        {
            var own = ownTurn.TryGetValue(chunk.TranscriptId, out var found) ? found : new OwnTurn(chunk.Created);
            bool IsOwn(PriorTurn turn) => own.ExchangeId.Length > 0 && turn.ExchangeId == own.ExchangeId;
            return chunk with
            {
                Before = turns.Where(turn => turn.Said < own.Said && !IsOwn(turn)).OrderBy(turn => turn.Said).TakeLast(Math.Max(0, before)).ToList(),
                After = turns.Where(turn => turn.Said > own.Said && !IsOwn(turn)).OrderBy(turn => turn.Said).Take(Math.Max(0, after)).ToList(),
                Own = turns.FirstOrDefault(IsOwn),
            };
        }).ToList();

    // Turns and chunks handed to the call instead of read from the tables, each turn {prompt, response, chunks: [{author, kind, chunk}]} oldest first, a minute apart,
    // so what a reply makes of known words can be judged. decision-a-try-has-the-copy-judge-chunks-with-known-answers
    public const string SayingsField = "sayings";

    public static IReadOnlyList<Bronze> Given(System.Text.Json.Nodes.JsonArray sayings, DateTime now)
    {
        var turns = sayings.OfType<System.Text.Json.Nodes.JsonObject>().Select((saying, index) => (Saying: saying, Id: $"saying-{index + 1}", Said: now.AddMinutes(index - sayings.Count))).ToList();
        var chunks = turns.SelectMany(turn => (turn.Saying["chunks"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
            .Select((chunk, position) => new Bronze(turn.Id, ChunkDistilling.Text(chunk["author"]), position, ChunkKinds.Kept(ChunkDistilling.Text(chunk["kind"])), ChunkDistilling.Text(chunk["chunk"]), turn.Said, []))).ToList();
        return WithTurnsAround(chunks, turns.ToDictionary(turn => turn.Id, turn => new OwnTurn(turn.Said, turn.Id), StringComparer.Ordinal),
            turns.Select(turn => new PriorTurn(ChunkDistilling.Text(turn.Saying["prompt"]), ChunkDistilling.Text(turn.Saying["response"]), turn.Said, turn.Id)).ToList());
    }

    // Facts handed to the same call as already known, each {author, subject, fact}, so what it joins to them can be judged too.
    public const string KnownField = "known";

    public static IReadOnlyList<SilverRow> GivenKnown(string userId, System.Text.Json.Nodes.JsonArray? known, DateTime now)
        => (known ?? []).OfType<System.Text.Json.Nodes.JsonObject>().Select((item, index) => Row(userId, Subject(ChunkDistilling.Text(item["subject"])), ChunkDistilling.Text(item["fact"]), ChunkKinds.Fact, true,
            [($"known-{index + 1}|{ChunkDistilling.Text(item["author"])}|1", $"known-{index + 1}", now.AddDays(-1))], now.AddDays(-1), string.Empty)).ToList();

    // The mark the next call starts after: the newest Bronze this call read, written as a Silver row of no subject that no reader counts.
    public static SilverRow ReadThrough(string userId, IReadOnlyList<Bronze> chunks, DateTime rechunked, string model)
        => new(userId, ReadThroughId, string.Empty, string.Empty, string.Empty, false, 0, [], [], chunks.Max(chunk => chunk.Created), null, false, model, rechunked);

    // A version is current unless it was written to end its fact.
    private const string NotEnded = "coalesce(IsCurrent, true)";

    // Silver's current facts, a version each SilverId's newest, the ended ones, the read-through marks and the fold's old rows left out.
    public static string CurrentRows
        => $"{EveTables.SilverChunks} | where isnotempty(SilverId) and SilverId !startswith '{ReadThroughPrefix}' | summarize arg_max(Rechunked, *) by SilverId | where {NotEnded}";

    // Each turn's words are written once, ahead of the chunks made from it; written under every chunk, they were most of what a call sent.
    public static string Prompt(IReadOnlyList<Bronze> chunks, IReadOnlyList<SilverRow>? known = null)
    {
        var text = new StringBuilder(KnownSilver.Block(known ?? []));
        for (int index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index];
            if (index == 0 || chunks[index - 1].TranscriptId != chunk.TranscriptId)
                AppendTurn(text, chunk);
            text.Append(CultureInfo.InvariantCulture, $"{index + 1}. [{ChunkDistilling.Speaker(chunk.Author)}, {chunk.Kind}, said {Day(chunk.Created)}] {chunk.Chunk.Trim()}\n");
        }
        return text.ToString();
    }

    private static void AppendTurn(StringBuilder text, Bronze chunk)
    {
        text.Append(CultureInfo.InvariantCulture, $"Turn of {Day(chunk.Created)}\n");
        foreach (var turn in chunk.Before.OrderBy(turn => turn.Said))
            text.Append(CultureInfo.InvariantCulture, $"   Turn before, {Day(turn.Said)}: person: {Cut(turn.Prompt)} | eve: {Cut(turn.Response)}\n");
        foreach (var turn in chunk.After.OrderBy(turn => turn.Said))
            text.Append(CultureInfo.InvariantCulture, $"   Turn after, {Day(turn.Said)}: person: {Cut(turn.Prompt)} | eve: {Cut(turn.Response)}\n");
        if (chunk.Own is { } own)
            text.Append(CultureInfo.InvariantCulture, $"   Its own words: person: {Cut(own.Prompt, MostCharactersOfOwnTurn)} | eve: {Cut(own.Response, MostCharactersOfOwnTurn)}\n");
    }

    public static IReadOnlyList<Refinement> Parse(string response)
    {
        var refinements = new List<Refinement>();
        foreach (var item in ChunkDistilling.Facts(response))
        {
            string fact = ChunkDistilling.Text(item["fact"]);
            bool lasting = item["lasting"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out bool flag) && flag;
            if (fact.Length > 0)
                refinements.Add(new Refinement(ChunkDistilling.Text(item["subject"]), fact, ChunkDistilling.Text(item["kind"]), lasting, ChunkDistilling.Numbers(item["chunks"]))
                    { Known = item["known"] is System.Text.Json.Nodes.JsonValue known && known.TryGetValue(out int number) ? number : 0 });
        }
        return refinements;
    }

    // The chunks a reply says are wrong, each once; a reply that lists none reads as none.
    public static IReadOnlyList<Misreading> ParseWrong(string response)
        => ChunkDistilling.List(response, "wrong")
            .Select(item => new Misreading(item["chunk"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out int number) ? number : 0,
                ChunkDistilling.Text(item["subject"]), ChunkDistilling.Text(item["fact"]), ChunkDistilling.Text(item["kind"])))
            .Where(misreading => misreading.Chunk > 0).DistinctBy(misreading => misreading.Chunk).ToList();

    // Whether a reply holds its whole JSON: one cut off at MaxTokens never closes it, and read as an answer every chunk would pass as worth nothing alone.
    public static bool IsWhole(string response) => ChunkDistilling.FactList(response) is not null;

    // What one read holds as the calls it is asked in, each of whole turns within a call's limits and a longer turn alone, so the read-through mark can stand
    // after any of them.
    public static IReadOnlyList<IReadOnlyList<Bronze>> Batches(IReadOnlyList<Bronze> read)
    {
        var batches = new List<List<Bronze>>();
        int turns = 0;
        foreach (var turn in read.GroupBy(chunk => chunk.Created).OrderBy(turn => turn.Key).Select(turn => turn.ToList()))
        {
            if (batches.Count == 0 || turns == MostTurnsPerCall || batches[^1].Count + turn.Count > MostChunksPerCall)
            {
                batches.Add([]);
                turns = 0;
            }
            batches[^1].AddRange(turn);
            turns++;
        }
        return batches;
    }

    // One call's chunks asked in parts of MostChunksPerCall, a part cut off asked again in halves, so a turn of any length is read through and never
    // stops the turns behind it; each part numbers its own chunks and is gated on them, and one part's failure fails the call, which writes nothing.
    public static async Task<(Outcome? Outcome, string Error)> AskInPartsAsync(string userId, IReadOnlyList<Bronze> chunks, DateTime rechunked, string model,
        Func<string, string, CancellationToken, Task<(string Text, string Error)>> ask, CancellationToken cancellationToken, IReadOnlyList<SilverRow>? known = null)
    {
        if (chunks.Count > MostChunksPerCall)
            return Together(await Task.WhenAll(chunks.Chunk(MostChunksPerCall).Select(part => AskInPartsAsync(userId, part, rechunked, model, ask, cancellationToken, known))).ConfigureAwait(false));
        var (text, error) = await ask(Instruction, Prompt(chunks, known), cancellationToken).ConfigureAwait(false);
        if (error.Length > 0)
            return (null, error);
        if (IsWhole(text))
            return (Gate(userId, chunks, Parse(text), rechunked, model, ParseWrong(text), known), string.Empty);
        if (chunks.Count == 1)
            return (null, $"the reply to one chunk, {chunks[0].Key}, was cut off at {text.Length.ToString(CultureInfo.InvariantCulture)} characters");
        return Together(await Task.WhenAll(chunks.Chunk((chunks.Count + 1) / 2).Select(part => AskInPartsAsync(userId, part, rechunked, model, ask, cancellationToken, known))).ConfigureAwait(false));
    }

    // The parts as one outcome, a fact two parts made one row listing the chunks behind both, or the first part's error.
    public static (Outcome? Outcome, string Error) Together(IReadOnlyList<(Outcome? Outcome, string Error)> parts)
    {
        if (parts.FirstOrDefault(part => part.Outcome is null) is { Error.Length: > 0 } failed)
            return failed;
        var outcomes = parts.Select(part => part.Outcome!).ToList();
        return (new Outcome(Merged(outcomes.SelectMany(outcome => outcome.Rows)), outcomes.SelectMany(outcome => outcome.Quarantine).ToList(),
            outcomes.SelectMany(outcome => outcome.Passed).ToList()), string.Empty);
    }

    private static List<SilverRow> Merged(IEnumerable<SilverRow> made)
        => made.GroupBy(row => row.SilverId, StringComparer.Ordinal).Select(same => Joined(same.First(), same.Skip(1))).ToList();

    // The gates between Bronze and Silver: a fact enters Silver only with a subject it names, one sentence, its detail, one speaker, no talk of eve's build and a Bronze chunk behind it;
    // one that fails is quarantined with its reason rather than lost, and facts that say the same thing become one row listing every chunk. A misread
    // chunk is quarantined itself, stands behind what was meant alone, and leaves any other fact that cites it. A fact that repeats a known one takes its words,
    // so its row is a new version of that one. decision-a-fact-said-again-joins-the-silver-that-says-it
    public static Outcome Gate(string userId, IReadOnlyList<Bronze> chunks, IReadOnlyList<Refinement> refinements, DateTime rechunked, string model,
        IReadOnlyList<Misreading>? misreadings = null, IReadOnlyList<SilverRow>? known = null)
    {
        var made = new List<SilverRow>();
        var wrong = (misreadings ?? []).Where(misreading => misreading.Chunk <= chunks.Count && misreading.Of(chunks[misreading.Chunk - 1].Chunk)).ToList();
        var misread = wrong.Select(misreading => misreading.Chunk).ToHashSet();
        var quarantine = wrong.Select(misreading => (Chunk: chunks[misreading.Chunk - 1], About: Subject(misreading.Subject)))
            .Select(found => new Quarantined(userId, found.About, found.Chunk.Chunk.Trim(), [found.Chunk.Key], [found.Chunk.TranscriptId], Misread, rechunked)).ToList();
        var meant = wrong.Select(misreading => new Refinement(misreading.Subject, misreading.Meant, misreading.Kind, false, [misreading.Chunk])).ToList();
        var others = refinements.Where(refinement => refinement.Chunks.Count == 0 || !refinement.Chunks.All(misread.Contains))
            .Select(refinement => refinement with { Chunks = refinement.Chunks.Where(number => !misread.Contains(number)).ToList() });
        foreach (var (refinement, mended) in meant.Select(refinement => (refinement, true)).Concat(others.Select(refinement => (refinement, false))))
        {
            var behind = OneSpeaker(refinement.Chunks.Where(number => number <= chunks.Count).Select(number => chunks[number - 1]).ToList());
            string subject = Subject(refinement.Subject);
            string fact = refinement.Fact.Trim();
            if (KnownSilver.Repeated(known ?? [], refinement.Known, fact, behind) is { } held && Refusal(held.Subject, held.Chunk, behind) is null)
                (subject, fact) = (held.Subject, held.Chunk);
            string? reason = Refusal(subject, fact, behind);
            if (reason is not null)
            {
                quarantine.Add(new Quarantined(userId, subject, fact, behind.Select(chunk => chunk.Key).ToList(),
                    behind.Select(chunk => chunk.TranscriptId).Distinct(StringComparer.Ordinal).ToList(), reason, rechunked));
                continue;
            }
            string kind = refinement.Kind.Length > 0 ? refinement.Kind : behind[^1].Kind;
            made.Add(Row(userId, subject, fact, kind, refinement.Lasting, behind.Select(chunk => (chunk.Key, chunk.TranscriptId, chunk.Created)), rechunked, model) with { Mended = mended });
        }
        var cited = refinements.SelectMany(refinement => refinement.Chunks).Where(number => number <= chunks.Count).Concat(misread).ToHashSet();
        var passed = chunks.Where((_, index) => !cited.Contains(index + 1)).Select(chunk => chunk.Key).ToList();
        return new Outcome(Merged(made), quarantine, passed);
    }

    // The first gate a fact fails, or null when it passes them all.
    private static string? Refusal(string subject, string fact, IReadOnlyList<Bronze> behind)
        => subject.Length == 0 ? NoSubject
            : behind.Count == 0 ? NoBronze
            : behind.Select(chunk => ChunkDistilling.Speaker(chunk.Author)).Distinct().Count() > 1 ? MixedSpeakers
            : !NamesSubject(fact, subject) ? SubjectUnnamed
            : Stems(fact).All(word => Stems(subject).Any(named => PluralForms.Same(word, named))) ? NothingSaid
            : Sentences(fact) > 1 ? MoreThanOneFact
            : PlaceholderIn(fact).Length > 0 ? Placeholder
            : BuildTermIn(fact, subject).Length > 0 ? AboutEve
            : null;

    // A turn's summary retells what both sides said, so a small model cites it beside the chunk it retells: it is left out where one side's own chunk stands behind
    // the fact, and the fact is joined across speakers only when the person's words and eve's both do.
    private static List<Bronze> OneSpeaker(List<Bronze> behind)
    {
        var own = behind.Where(chunk => chunk.Author != TranscriptLanes.TurnSummaryAuthor).ToList();
        return own.Count > 0 ? own : behind;
    }

    // A late turn that says a fact Silver already holds reopens it: the new version lists every Bronze chunk behind both and keeps the earliest
    // ValidFrom; a fact whose chunks are all already behind its current version writes nothing, unless it is a mend held without its vector.
    public static IReadOnlyList<SilverRow> Revise(IReadOnlyList<SilverRow> current, IReadOnlyList<SilverRow> made)
    {
        var byId = current.GroupBy(row => row.SilverId, StringComparer.Ordinal).ToDictionary(same => same.Key, same => same.MaxBy(row => row.Rechunked)!, StringComparer.Ordinal);
        var written = new List<SilverRow>();
        foreach (var row in made)
        {
            if (!byId.TryGetValue(row.SilverId, out var held))
                written.Add(row);
            else if (row.BronzeKeys.Except(held.BronzeKeys, StringComparer.Ordinal).Any() || (row.Mended && !held.Mended))
                written.Add(Joined(row, [held]));
        }
        return written;
    }

    // Whether a fact names its subject: every word of the subject in the fact, in any order and singular or plural, since "Each lexicon tool takes only
    // a name" names lexicon tools; a pronoun, or a subject only the reply knew, still fails.
    public static bool NamesSubject(string fact, string subject)
    {
        var said = Stems(fact).ToList();
        var named = Stems(subject).ToList();
        return Words(fact).Contains(Subject(subject), StringComparison.Ordinal) || (named.Count > 0 && named.All(word => said.Any(other => PluralForms.Same(word, other))));
    }

    // Words that join a name's parts and so may differ between the subject and its fact.
    private static readonly HashSet<string> JoiningWords = new(StringComparer.Ordinal) { "the", "a", "an", "of", "for", "in", "on", "and", "to" };

    // Each word in lower case without its punctuation, possessive, the joining words left out.
    private static IEnumerable<string> Stems(string text)
        => new string(text.ToLowerInvariant().Replace("\u2019s", string.Empty, StringComparison.Ordinal).Replace("'s", string.Empty, StringComparison.Ordinal)
                .Select(letter => char.IsLetterOrDigit(letter) || letter == '_' ? letter : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !JoiningWords.Contains(word));

    // One subject for one thing however it was said: lower case, single spaces, no leading article or trailing stop, so "The Snow." is snow.
    public static string Subject(string said)
    {
        string subject = Words(said).TrimEnd('.', ',', ';', ':', '!', '?').Trim();
        foreach (string article in new[] { "the ", "a ", "an " })
            if (subject.StartsWith(article, StringComparison.Ordinal))
                return subject[article.Length..].Trim();
        return subject;
    }

    // The same person, subject and words make the same id, so a fact said again is a new version of its row and never a second row.
    public static string SilverIdOf(string userId, string subject, string fact)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{userId}|{subject}|{Said(fact)}"));
        return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    private static SilverRow Row(string userId, string subject, string fact, string kind, bool lasting, IEnumerable<(string Key, string TranscriptId, DateTime Created)> behind, DateTime rechunked, string model)
    {
        var sources = behind.ToList();
        return new SilverRow(userId, SilverIdOf(userId, subject, fact), subject, fact, kind, lasting, sources.Count, sources.Select(source => source.Key).ToList(),
            sources.Select(source => source.TranscriptId).Distinct(StringComparer.Ordinal).ToList(), sources.Min(source => source.Created), null, true, model, rechunked);
    }

    private static SilverRow Joined(SilverRow first, IEnumerable<SilverRow> others)
    {
        var all = others.Prepend(first).ToList();
        var keys = all.SelectMany(row => row.BronzeKeys).Distinct(StringComparer.Ordinal).ToList();
        return first with
        {
            Count = keys.Count,
            BronzeKeys = keys,
            TranscriptIds = all.SelectMany(row => row.TranscriptIds).Distinct(StringComparer.Ordinal).ToList(),
            ValidFrom = all.Min(row => row.ValidFrom),
            Lasting = all.Any(row => row.Lasting),
            Mended = all.Any(row => row.Mended),
        };
    }

    // A sentence's words alone, so two that differ in case, spacing or a last stop are one.
    public static string Said(string sentence) => Words(sentence).TrimEnd('.', '!', '?').Trim();

    private static string Words(string text) => string.Join(' ', text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Words whose full stop ends no sentence, so "Mr. Lee moved to Mt. Vernon." is one fact.
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
        { "mr", "mrs", "ms", "dr", "prof", "st", "mt", "jr", "sr", "vs", "v", "ltd", "inc", "co", "corp", "e.g", "i.e", "a.m", "p.m" };

    // The sentences a fact holds: one, and one more for each stop inside it that ends a sentence, an abbreviation's or an initial's left out.
    public static int Sentences(string fact)
        => 1 + fact.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SkipLast(1).Count(word => word[^1] is '!' or '?' or ';' || (word[^1] == '.' && !IsAbbreviation(word)));

    private static bool IsAbbreviation(string word)
    {
        string said = word[..^1].TrimStart('(', '"', '\'');
        return Abbreviations.Contains(said) || (said.Length == 1 && char.IsUpper(said[0]));
    }

    private static string Day(DateTime when) => when.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Cut(string text, int most = MostCharactersPerTurn)
    {
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= most ? line : line[..most] + "...";
    }
}
