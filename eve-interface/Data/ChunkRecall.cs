using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One chunk recall packed for a prompt: the turn it came from, when it was said, the chunk, the score the recall list sorted it by and what earned it.
public sealed record RecalledChunk(string TurnId, DateTimeOffset? Said, string Chunk, double Similarity, string Kind = ChunkKinds.Fact)
{
    public string Reason { get; init; } = string.Empty;
    public double? WordScore { get; init; }
    public double? PromptScore { get; init; }
    public string Equation { get; init; } = string.Empty;

    // Gold, Silver or Bronze, read from the pile's position, so the Transcripts page badges a packed memory with the tier it came from.
    public string Tier { get; init; } = string.Empty;

    // A Bronze chunk no Silver covers yet, packed with the turns said before its own.
    public bool Unrefined { get; init; }

    // Which of the prompt's chunks it was recalled for, from 1; 0 for a prompt of one chunk.
    public int PromptChunk { get; init; }
}

// The chunk pile, and the Chunks block of a Packed Prompt packed before v9: each of the person's chunks scored by the prompt's words and by the whole prompt, for the
// recall list to sort beside the transcripts. decision-recall-is-one-list-of-transcripts-and-chunks
public static class ChunkRecall
{
    public const string Label = "Chunks:";

    // The chunk pile: every chunk of the person's own side, the latest of each place in each turn, the turn being asked left out; how close the whole
    // prompt came, and each prompt word's best match against the chunk's vector or against a noun or place the chunk says, as the transcripts' pile
    // scores a turn. The chunks no word or the prompt comes near are left out, MostShown at most.
    public const int MostShown = 200;

    // Where the answer's chunk positions start in the pile, past any count of the person's own.
    public const int AnswerPositions = 1000;

    // Where a Gold row's positions start, past both sides' Bronze, so a Gold row never collapses into a Bronze chunk of the turn it names.
    public const int GoldPositions = 2000;

    // Where a Silver row's positions start, past Gold's, so the two tiers never share a key for the turn they name.
    public const int SilverPositions = 5000;

    // A pile row's tier read from its position, Gold 0, Silver 1, Bronze 2, so a tie in the recall list goes to the purer row: a Gold row matched by
    // its subject's name scores what any chunk that merely names the subject scores, and must win that tie.
    public static int Tier(int position) => position >= SilverPositions ? 1 : position >= GoldPositions ? 0 : 2;

    // Where a row stands among ties within its tier: Gold and Silver by their position, which ranks the best-known fact first; Bronze all alike.
    public static int Rank(int position) => Tier(position) == 2 ? 0 : position;

    public static string TierName(int position) => Tier(position) switch { 0 => ChunkTiers.Gold, 1 => ChunkTiers.Silver, _ => ChunkTiers.Bronze };

    // What a subject matched only by how it sounds scores, under a match by its name, so the name said exactly wins and a color word does not outrank it.
    public const double SpokenScore = 0.95;

    // A name's spoken key in KQL: its first letter, then its consonants, the letters speech-to-text spells differently left out.
    public static string SpokenKey(string column) => $"strcat(substring({column}, 0, 1), replace_regex(substring({column}, 1), \"[aeiouyhw]\", \"\"))";

    // Two names with one spoken key are one name only when they also share their first two letters and differ in length by one at most: Blu and blue, not Bill and ball.
    public static string SoundsLike(string column)
        => $"({column} == Word or (substring({column}, 0, 2) == substring(Word, 0, 2) and abs(strlen({column}) - strlen(Word)) <= 1))";

    public static string NameScore(string column) => $"iff({column} == Word, 1.0, {SpokenScore.ToString("0.0#", CultureInfo.InvariantCulture)})";

    // The confidence given an answer from before confidence was kept, when its words do not say it did not know.
    public const int Unrated = 50;

    // An old answer that said it did not know, in the ways eve has said it.
    public const string DidNotKnow = @"(?i)\bI (don't|do not|didn't|did not) (know|have)\b|\b(never|not) (told|given|mentioned|said)\b|\bno record\b";

    // The prompt's own words, lowercase, so a subject named in a word the parse does not call a noun, "What is blue like?", is still found by name.
    public static IReadOnlyList<string> PromptNames(string prompt)
        => System.Text.RegularExpressions.Regex.Matches(prompt ?? string.Empty, @"\p{L}+").Select(match => match.Value.ToLowerInvariant())
            .Where(word => word.Length >= 2).Distinct(StringComparer.Ordinal).Take(RecallQueries.MostWordsSearched).ToArray();

    // The words that named a recalled Gold or Silver row, so each weighs in its rows' Word Score though the parse never made it a prompt noun.
    public static IEnumerable<string> SubjectWords(IEnumerable<ChunkCandidate> chunks)
        => (chunks ?? []).Where(chunk => Tier(chunk.Position) < 2).SelectMany(chunk => chunk.Terms).Select(term => term.Noun).Distinct(StringComparer.Ordinal);

    public static string Pile(IReadOnlyList<double> promptVector, IEnumerable<PromptWord> words, string userId, string currentTurnId, double rarityBar, string prompt = "",
        IReadOnlyList<IReadOnlyList<double>>? promptChunkVectors = null)
    {
        // Each Prompt Chunk is scored against every chunk in the one read, so a prompt of eight costs one query, not eight.
        var each = promptChunkVectors is { Count: > 1 } ? promptChunkVectors : [promptVector];
        bool chunked = each.Count > 1;
        string Columns() => string.Join(", ", each.Select((_, index) => $"P{index + 1}"));
        string Name(int index) => chunked ? $"PromptVector{index + 1}" : "PromptVector";
        var named = PromptNames(prompt).Select(KustoText.Quote).ToArray();
        var searched = (words ?? []).Where(word => word.Embedding is JsonArray { Count: > 0 }).Take(RecallQueries.MostWordsSearched).ToArray();
        // Each closeness is worked out where the vectors are read and the vectors go no further; carried on, they were most of a prompt's wait.
        // platform-a-query-that-runs-out-of-memory-answers-with-no-rows
        string closeness = chunked
            ? string.Join(", ", each.Select((vector, index) => $"P{index + 1} = " + (vector.Count == 0 ? "0.0" : $"round(coalesce(series_cosine_similarity(Embedding, {Name(index)}), 0.0), 4)")))
            : "PromptSimilarity = series_cosine_similarity(Embedding, PromptVector)";
        string near = (rarityBar * 0.5).ToString("0.00##", CultureInfo.InvariantCulture);
        return string.Join("\n",
            string.Join("\n", each.Select((vector, index) => $"let {Name(index)} = dynamic({RecallQueries.Shortened(new JsonArray(vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()))});")),
            string.Concat(searched.Select((word, index) => $"let WordVector{index} = dynamic({RecallQueries.Shortened((JsonArray)word.Embedding!)});\n"))
                + $"let Words = datatable(Index:long, Noun:string, Kind:string) [{string.Join(", ", searched.Select((word, index) => $"{index}, {KustoText.Quote(word.Noun)}, {KustoText.Quote(word.Kind)}"))}];",
            $"let SaidWords = datatable(Noun:string) [{string.Join(", ", named)}];",
            // The person's current Silver, read once for the rows it adds and the Bronze it covers. Only a mend has a vector, so only it is found by meaning.
            $"let CurrentSilver = materialize({ChunkRechunking.CurrentRows} | where UserId == {KustoText.Quote(userId)} and isnotempty(Chunk)",
            $"| extend Mended = coalesce(array_length(Embedding), 0) > 0 | extend {string.Join(", ", each.Select((vector, index) => (chunked ? $"P{index + 1}" : "PromptSimilarity") + " = " + (vector.Count == 0 ? "0.0" : $"iff(Mended, round(coalesce(series_cosine_similarity(Embedding, {Name(index)}), 0.0), 4), 0.0)")))}",
            $"| project SilverId, Subject, Chunk, Kind, BronzeKeys, TranscriptIds, ValidFrom, Mended, {(chunked ? $"{Columns()}, PromptSimilarity = max_of({Columns()})" : "PromptSimilarity")});",
            $"let Mine = materialize({EveTables.Chunks}",
            $"| where UserId == {KustoText.Quote(userId)} and Author in (\"{TranscriptLanes.UserSummaryAuthor}\", \"{TranscriptLanes.EveSummaryAuthor}\") and TranscriptId != {KustoText.Quote(currentTurnId)}",
            // Each side numbers its chunks from 1, so the answer's are set past the person's or the two sides would collapse into one.
            $"| extend Written = ingestion_time(), Position = iff(Author == \"{TranscriptLanes.EveSummaryAuthor}\", Position + {AnswerPositions}, Position), {closeness}",
            "| project-away Embedding);",
            $"let Latest = materialize({Chunks.LatestWrite("Mine")}",
            $"| summarize arg_max(Written, Created, Chunk, {(chunked ? Columns() : "PromptSimilarity")}, Kind, Author) by TranscriptId, Position",
            // A question asked before matches a question best and answers nothing, so it never comes back as a memory.
            $"| where Kind != \"{ChunkKinds.Question}\");",
            // An answer is trusted as far as it was sure: a 0 was "I don't know" and is not recalled; one from before confidence was kept is read from
            // its words, 0 when it said it did not know and Unrated otherwise.
            // decision-every-answer-carries-its-confidence
            $"let Sure = {EveTables.Transcripts} | where TranscriptId in ((Latest | distinct TranscriptId)) and Role == '{TranscriptRoles.Exchange}'",
            "| summarize Answered = take_any(Answered), Confidence = max(toint(Payload.Confidence)), Response = take_any(Response) by TranscriptId",
            $"| extend Confidence = coalesce(Confidence, iff(Response matches regex {KustoText.Quote(DidNotKnow)}, 0, {Unrated}));",
            // Like is compared with like: a noun with the nouns a chunk says, a place with its places, and the prompt's chunks with the chunk itself.
            // A new turn has no summary, so its entities are the ones found in its own words, and each counts only in a chunk that says it.
            $"let Said = materialize({EveTables.TranscriptEntities} | where TranscriptId in ((Latest | distinct TranscriptId)) | distinct TranscriptId, Entity, Kind);",
            // Each distinct word is scored once against every word of the prompt, by the place each has in Words.
            $"let Close = materialize({EveTables.EntityVectors} | where Entity in ((Said | distinct Entity))",
            $"| project Entity, Similarities = {(searched.Length == 0 ? "dynamic([])" : $"pack_array({string.Join(", ", searched.Select((_, index) => $"series_cosine_similarity(Embedding, WordVector{index})"))})")}",
            $"| mv-expand with_itemindex=Index Similarity = Similarities to typeof(real) | where Similarity >= {near}",
            "| join kind=inner Words on Index | summarize Similarity = max(Similarity) by Entity, Noun, Kind);",
            "let Hits = Close | join kind=inner Said on Entity, Kind",
            "| project TranscriptId, Entity, Noun, Similarity",
            "| join kind=inner (Latest | project TranscriptId, Position, Chunk) on TranscriptId",
            "| where Chunk contains Entity",
            "| summarize arg_max(Similarity, Entity) by TranscriptId, Position, Noun | project-rename Matched = Entity;",
            // Gold has no vector: a subject's current Gold joins the pile when a prompt word is that subject, by name or by how it sounds, its meaning unread.
            // decision-a-subject-is-matched-by-how-it-sounds
            // A prompt noun keeps its own spelling, so its weight finds it; any other word of the prompt stands as itself.
            "let SubjectWords = union (Words | project Noun, First = 0), (SaidWords | extend First = 1) | extend Word = tolower(Noun)",
            $"| summarize arg_min(First, Noun) by Word | extend Spoken = {SpokenKey("Word")} | project Noun, Word, Spoken;",
            $"let Gold = {ChunkDistilling.CurrentQuery} | where UserId == {KustoText.Quote(userId)}",
            $"| extend Spoken = {SpokenKey("Subject")}",
            $"| join kind=inner SubjectWords on Spoken | where {SoundsLike("Subject")}",
            // Once each prompt word has found its subjects, so a fact is never lost by being kept under another.
            ChunkDistilling.OncePerFact(", Noun"),
            // A subject's Gold all scores the same by name, so its positions rank it by the turns that said each fact, the most said first, and a tie reads them in that order.
            "| order by array_length(TranscriptIds) desc, LastSaid desc",
            $"| serialize Position = toint({GoldPositions} + row_number())",
            "| project TurnId = tostring(TranscriptIds[-1]), Position, Created = LastSaid, Chunk, Kind, PromptSimilarity = 0.0,",
            $"  Terms = pack_array(bag_pack(\"Noun\", Noun, \"Similarity\", {NameScore("Subject")}, \"Matched\", Subject)), Evidence = ChunkKeys, TurnIds = TranscriptIds;",
            // A recalled Gold row stands for the Silver and Bronze it was made from, so those leave the pile and are counted as its Evidence, never packed beside it.
            "let UnderGold = toscalar(Gold | mv-expand BronzeKey = Evidence to typeof(string) | summarize make_set(BronzeKey));",
            // A subject's current Silver joins by name as Gold does, unless a recalled Gold row already holds all its Bronze.
            $"let SilverNamed = CurrentSilver | extend Subject = tolower(Subject) | extend Spoken = {SpokenKey("Subject")}",
            $"| join kind=inner SubjectWords on Spoken | where {SoundsLike("Subject")}",
            $"| summarize NamedTerms = make_list(bag_pack(\"Noun\", Noun, \"Similarity\", {NameScore("Subject")}, \"Matched\", Subject)) by SilverId;",
            // A mend joins by its meaning and by the prompt's words it says, since the misread chunk that would have led to it is left out of the pile.
            // decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall
            "let SilverSaid = CurrentSilver | where Mended | extend Every = 1 | join kind=inner (Words | project Noun, Every = 1) on Every | where Chunk has Noun",
            "| summarize SaidTerms = make_list(bag_pack(\"Noun\", Noun, \"Similarity\", 1.0, \"Matched\", Noun)) by SilverId;",
            "let Silver = CurrentSilver | join kind=leftouter SilverNamed on SilverId | join kind=leftouter SilverSaid on SilverId",
            "| extend Terms = array_concat(coalesce(NamedTerms, dynamic([])), coalesce(SaidTerms, dynamic([])))",
            $"| where array_length(Terms) > 0 or PromptSimilarity >= {near}",
            "| where array_length(set_difference(BronzeKeys, coalesce(UnderGold, dynamic([])))) > 0",
            "| order by array_length(TranscriptIds) desc, ValidFrom desc",
            $"| serialize Position = toint({SilverPositions} + row_number())",
            $"| project TurnId = tostring(TranscriptIds[-1]), Position, Created = ValidFrom, Chunk, Kind, PromptSimilarity, Terms, Evidence = BronzeKeys, TurnIds = TranscriptIds{(chunked ? $", PromptSimilarities = pack_array({Columns()})" : string.Empty)};",
            "let Beneath = union Gold, Silver | mv-expand BronzeKey = Evidence to typeof(string) | distinct BronzeKey;",
            // A Bronze chunk is unrefined while no Re-Chunk, this reading's or an earlier one's, has read past it and no Silver row stands on it: it alone carries the turns before its own.
            $"let ReadThrough = coalesce(toscalar({EveTables.SilverChunks} | where UserId == {KustoText.Quote(userId)} and SilverId startswith '{ChunkRechunking.ReadThroughPrefix}' | summarize max(ValidFrom)), datetime(1900-01-01));",
            "let Refined = CurrentSilver | mv-expand BronzeKey = BronzeKeys to typeof(string) | distinct BronzeKey;",
            // A chunk Re-Chunk found its turn does not bear out is no memory; matched by its words too, so a place chunked again is read afresh.
            // decision-a-misread-chunk-is-mended-in-silver-and-left-out-of-recall
            $"let Misread = {ChunkRechunking.MisreadRows(userId)} | project Key, ChunkText;",
            "let Bronze = Latest",
            $"| extend Key = strcat(TranscriptId, \"|\", Author, \"|\", tostring(iff(Author == \"{TranscriptLanes.EveSummaryAuthor}\", Position - {AnswerPositions}, Position)))",
            "| where Key !in (Beneath) | extend ChunkText = trim(@\"\\s+\", Chunk) | join kind=leftanti Misread on Key, ChunkText"
                + (chunked ? $"\n| extend PromptSimilarities = pack_array({Columns()}), PromptSimilarity = max_of({Columns()})" : string.Empty),
            "| join kind=leftouter (Hits | summarize Terms = make_list(bag_pack(\"Noun\", Noun, \"Similarity\", round(Similarity, 4), \"Matched\", Matched)), Nearest = max(Similarity) by TranscriptId, Position) on TranscriptId, Position",
            $"| where PromptSimilarity >= {near} or Nearest >= {near}",
            "| join kind=leftouter Sure on TranscriptId",
            $"| extend Trust = iff(Author == \"{TranscriptLanes.EveSummaryAuthor}\", iff(Answered == false, 0.0, Confidence / 100.0), 1.0)",
            "| where Trust > 0",
            "| extend Closest = max_of(PromptSimilarity, coalesce(Nearest, 0.0)) * Trust",
            $"| top {(MostShown * each.Count).ToString(CultureInfo.InvariantCulture)} by Closest desc",
            // Joined, and only to the rows kept: looked for in one set of every key Silver stands on, each row read the whole set, slower as Silver grew.
            "| join kind=leftouter Refined on $left.Key == $right.BronzeKey | extend Unrefined = Created > ReadThrough and isempty(BronzeKey)",
            $"| project TurnId = TranscriptId, Position = toint(Position), Created, Chunk, Kind, PromptSimilarity = round(PromptSimilarity, 4), Terms, Unrefined{(chunked ? ", PromptSimilarities" : string.Empty)};",
            "union Bronze, Silver, Gold");
    }

    // The chunk pile's rows as candidates.
    public static IReadOnlyList<ChunkCandidate> ReadPile(IReadOnlyList<JsonObject> rows)
        => (rows ?? []).Select(row => new ChunkCandidate(
                row["TurnId"]?.ToString() ?? string.Empty,
                row["Position"] is JsonValue position && position.TryGetValue(out int at) ? at : int.TryParse(row["Position"]?.ToString(), out int parsed) ? parsed : 0,
                DateTimeOffset.TryParse(row["Created"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var said) ? said : null,
                (row["Chunk"]?.ToString() ?? string.Empty).Trim(),
                row["Kind"]?.ToString() is { Length: > 0 } kind ? kind : ChunkKinds.Fact,
                Number(row["PromptSimilarity"]),
                Terms(row["Terms"]))
            {
                Unrefined = string.Equals(row["Unrefined"]?.ToString(), "true", StringComparison.OrdinalIgnoreCase),
                PromptSimilarities = List(row["PromptSimilarities"]).Select(Number).ToArray(),
                TurnIds = List(row["TurnIds"]).Select(id => id?.ToString() ?? string.Empty).Where(id => id.Length > 0).ToArray(),
            })
            .Where(chunk => chunk.Chunk.Length > 0).ToArray();

    private static IReadOnlyList<ChunkTerm> Terms(JsonNode? terms)
        => List(terms).OfType<JsonObject>()
            .Select(term => new ChunkTerm(term["Noun"]?.ToString() ?? string.Empty, Number(term["Similarity"]), term["Matched"]?.ToString() ?? string.Empty))
            .Where(term => term.Noun.Length > 0).ToArray();

    // A dynamic column's list, which the cluster returns as an array or as its text.
    private static JsonArray List(JsonNode? node)
        => node as JsonArray ?? (node is JsonValue text && text.TryGetValue(out string? json) && json.TrimStart().StartsWith('[') ? JsonNode.Parse(json) as JsonArray : null) ?? [];

    private static double Number(JsonNode? node)
        => node is JsonValue value && value.TryGetValue(out double number) ? number
            : double.TryParse(node?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;

    // The chunks a Packed Prompt's Chunks block holds, read back from its lines, for a run whose stored recall kept none; how close each came is
    // not in the block, so it reads as 0.
    public static IReadOnlyList<RecalledChunk> ReadBlock(string? packedPrompt)
    {
        var lines = (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n');
        int start = Array.FindIndex(lines, line => line.Trim() == Label);
        if (start < 0)
            return [];
        var chunks = new List<RecalledChunk>();
        foreach (string line in lines.Skip(start + 1))
        {
            var parts = line.Split(" · ", 3);
            if (parts.Length < 3)
                break;
            var said = DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null;
            chunks.Add(new RecalledChunk(string.Empty, said, parts[2].Trim(), 0, parts[1].Trim()));
        }
        return chunks;
    }

    public static string Day(DateTimeOffset? said)
        => said is { } at ? at.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "undated";

    // The chunks a recall record kept, as packedChunks carries them.
    public static IReadOnlyList<RecalledChunk> Read(JsonNode? packedChunks)
        => (packedChunks as JsonArray ?? []).OfType<JsonObject>().Select(chunk => new RecalledChunk(
                chunk["turnId"]?.ToString() ?? string.Empty,
                DateTimeOffset.TryParse(chunk["said"]?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null,
                chunk["chunk"]?.ToString() ?? string.Empty,
                chunk["similarity"] is JsonValue value && value.TryGetValue(out double similarity) ? similarity : 0,
                chunk["kind"]?.ToString() is { Length: > 0 } kind ? kind : ChunkKinds.Fact) { Reason = chunk["reason"]?.ToString() ?? string.Empty, WordScore = Score(chunk["wordScore"]), PromptScore = Score(chunk["promptScore"]), Equation = chunk["equation"]?.ToString() ?? string.Empty, Tier = chunk["tier"]?.ToString() ?? string.Empty })
            .Where(chunk => chunk.Chunk.Length > 0).ToArray();

    public static JsonObject ToJson(RecalledChunk chunk) => new()
    {
        ["turnId"] = chunk.TurnId,
        ["said"] = chunk.Said?.ToString("o", CultureInfo.InvariantCulture),
        ["chunk"] = chunk.Chunk,
        ["kind"] = chunk.Kind,
        ["reason"] = chunk.Reason,
        ["similarity"] = Math.Round(chunk.Similarity, 4),
        ["wordScore"] = chunk.WordScore,
        ["promptScore"] = chunk.PromptScore,
        ["equation"] = chunk.Equation,
        ["tier"] = chunk.Tier,
    };

    private static double? Score(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double score) ? score : null;
}
