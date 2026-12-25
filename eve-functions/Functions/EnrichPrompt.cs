using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace maas.Functions;

// The Enrich stage: embed the prompt for its own turn, read recall's pieces from small Data Explorer functions, rank in C# with RankTurns, and
// write the packed prompt with the instructions in force. decision-orchestration-lives-in-the-function-app
public static class EnrichPrompt
{
    // How many of RankTurns' closest turns the record keeps, the packed ones first, so a page can show what was not chosen; RankTurns' own picks
    // and defaults (PackFunction, RecallSimilarity, RecallPackedTurns, RecallEveWeight) are the only ones.
    public const int MaxSimilarTurns = 5;
    public const int MaxSimilarCandidates = 25;

    // A declared label rather than the hash of any text; Deploy compares the running one against it.
    public const string FingerprintSha256 = "e8ef17ac1e6bc22832e9d2d79007bf0adda5ef39749d2368efbb917ad361b7f3";

    public const string StepEmbed = "embed prompt";
    public const string StepQuery = "parse and embed words";
    public const string StepSimilar = "rank turns";
    public const string StepEnrich = "pack prompt";
    // The reads enrich_prompt makes before ranking, each its own step so each says when it ran and how long it took.
    public const string StepParse = "parse prompt";
    public const string StepEmbedWords = "embed words";
    public const string StepLocations = "find locations";
    public const string StepQueryChunks = "query chunks";
    public const string StepSaid = "read turns";
    public const string StepSettings = "read settings";
    public const string StepInstructions = "read instructions";
    public static readonly IReadOnlyList<string> Steps = [StepEmbed, StepQuery, StepSimilar, StepEnrich, StepParse, StepEmbedWords, StepLocations, StepSaid, StepSettings, StepInstructions, StepQueryChunks];

    // Without a user there is no memory to read, and reading everyone's would leak one user's turns into another's prompt.
    public const string NoUserMessage = "No user was named, so there is no memory to recall.";

    public const string LogTypeEnrich = "enrich";
    public const string LevelInfo = "INFO";
    public const string LevelWarn = "WARN";

    // The Windows ids whose IANA name in ICU's table is a link this host's tz database may not carry; .NET resolves every other id itself.
    private static readonly IReadOnlyDictionary<string, string> WindowsZonesWithRetiredNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["US Eastern Standard Time"] = "America/Indiana/Indianapolis",
            ["Argentina Standard Time"] = "America/Argentina/Buenos_Aires",
            ["Greenland Standard Time"] = "America/Nuuk",
            ["FLE Standard Time"] = "Europe/Kyiv",
            ["India Standard Time"] = "Asia/Kolkata",
            ["Nepal Standard Time"] = "Asia/Kathmandu",
            ["Myanmar Standard Time"] = "Asia/Yangon",
        };

    private static readonly Regex IsoDateStart = new(@"^\d{4}-\d{2}-\d{2}", RegexOptions.CultureInvariant);

    // A prompt embed_text could not embed fails Enrich, naming embed_text's reason when it gave one.
    public static List<double> ReadEmbedding(TextEmbedding? embedding)
    {
        if (embedding?.Vector is { Count: > 0 } vector)
            return vector;

        if (embedding?.Refusal is { Length: > 0 } refusal)
            throw new EnrichFailure(StepEmbed, "embed_text could not embed the prompt: " + refusal, refusal);

        throw new EnrichFailure(StepEmbed, "embed_text returned no vector for the prompt.");
    }

    // round(float(value), 4), or null for a value that is absent or not a number.
    public static double? Similarity(JsonNode? value)
    {
        if (value is null || !JsonKinds.TryReadPythonFloat(value, out double number))
            return null;

        return Math.Round(number, 4, MidpointRounding.ToEven);
    }

    // A copy of the turn carrying the score that put it in the prompt and the match that score measures, in plain words.
    private static JsonObject Explained(JsonObject turn, double threshold)
    {
        var copy = (JsonObject)turn.DeepClone();
        var culture = CultureInfo.InvariantCulture;

        if (Similarity(copy["similarity"]) is double similarity)
        {
            string Side(string key) => Similarity(copy[key]) is double value ? value.ToString("0.000", culture) : "none";
            copy["packScore"] = similarity.ToString("0.000", culture);
            string noun = JsonKinds.PythonText(copy["noun"]).Trim();
            string to = noun.Length > 0 ? $"the prompt's noun {noun}" : "the prompt";
            copy["packReason"] = $"its meaning is {similarity.ToString("0.000", culture)} similar to {to}, at or over the threshold {threshold.ToString("0.000", culture)} (prompt {Side("promptSimilarity")}, response {Side("responseSimilarity")})";
        }
        else
        {
            copy["packScore"] = string.Empty;
            copy["packReason"] = "it was recalled without a recorded score";
        }

        return copy;
    }

    // Analyze's best "when, said" and "when, happens" findings, by score and then by rank; the time it was said is headed just "when".
    public static List<string> WhenLines(IEnumerable<JsonObject?>? findings)
    {
        var lines = new List<string>();
        var rows = (findings ?? Enumerable.Empty<JsonObject?>()).OfType<JsonObject>().ToList();

        foreach (string question in new[] { "when, said", "when, happens" })
        {
            var best = rows
                // A row that did not run carries its reason in unread and "did not run" as its finding, which is not a time.
                .Where(row => JsonKinds.PythonText(row["question"]).Trim().ToLowerInvariant() == question
                              && JsonKinds.PythonText(row["finding"]).Trim().Length > 0
                              && JsonKinds.PythonText(row["unread"]).Trim().Length == 0)
                .OrderByDescending(row => JsonKinds.TryReadPythonFloat(row["score"], out double score) ? score : 0)
                .ThenBy(row => JsonKinds.TryReadPythonFloat(row["rank"], out double rank) ? Math.Truncate(rank) : 0)
                .FirstOrDefault();

            if (best is not null)
                lines.Add($"**{(question == "when, said" ? "when" : question)}**: {OneLine(JsonKinds.PythonText(best["finding"]))}");
        }

        return lines;
    }

    // The recalled turn's time in the speaker's zone, or in UTC said as UTC when no zone is known, never a wrong local time; anything unreadable
    // keeps the stored text. Minutes alone, since the stored seven-digit seconds are tokens a model pays for and reads nothing in.
    public static string FormatRecalledDatetime(string? value, string? timeZone = "")
    {
        string text = (value ?? string.Empty).Trim();
        string zoneId = (timeZone ?? string.Empty).Trim();
        if (text.Length == 0
            || !IsoDateStart.IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment))
            return text;
        string utc = moment.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC";
        if (zoneId.Length == 0)
            return utc;

        try
        {

            var zone = TimeZoneInfo.FindSystemTimeZoneById(
                WindowsZonesWithRetiredNames.TryGetValue(zoneId, out string? iana) ? iana : zoneId);

            return TimeZoneInfo.ConvertTime(moment, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return utc;
        }
    }

    // pack_prompt, private, no route and no tool. Each memory the recall list packed, then each instruction and when-line on a line of its own,
    // then the prompt last: decision-the-question-comes-last; each memory the recall list packed is transcripts and chunks alike, best score first under "----- Memory N", its score left to the report; a turn's time on a line once,
    // then each side, so the fewest tokens still read plainly; a transcript's turns before go with it, in the
    // order said, and a benchmark whose speakers are named says them. decision-the-packed-prompt-packs-memories-in-list-order
    public static string PackPrompt(
        string prompt, IEnumerable<JsonObject>? turns, IEnumerable<JsonObject?>? findings = null, string? timeZone = "", IEnumerable<string>? instructions = null,
        maas.Data.SpeakerNames? speakers = null, IReadOnlyList<maas.Data.RecalledChunk>? chunks = null, string? personName = null,
        IReadOnlyList<string>? promptChunks = null)
    {
        string user = speakers?.User is { Length: > 0 } named ? OneLine(named) : personName is { Length: > 0 } person ? OneLine(person) : "you";
        string assistant = speakers?.Assistant is { Length: > 0 } answering ? OneLine(answering) : "eve";
        var blocks = new List<string>();
        var heads = InstructionParts(instructions).Concat(WhenLines(findings)).ToList();

        // Each transcript with the turns before that lead into it, then each chunk, one list sorted by score; a tie keeps the order given.
        var memories = new List<(double? Score, string Kind, List<string> Lines, int PromptChunk)>();
        var leading = new List<string>();
        var chunkLeads = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var turn in turns ?? Enumerable.Empty<JsonObject>())
        {
            string when = FormatRecalledDatetime(JsonKinds.FirstText(turn["dateTime"], turn["timestamp"]), timeZone);
            if (JsonKinds.IsTruthy(turn["precedesChunk"]))
            {
                // A turn before an unrefined chunk is cut as Re-Chunk cuts it, since it only says what the chunk leans on.
                string chunkTurn = JsonKinds.StringOrNull(turn["precedes"]) ?? string.Empty;
                if (!chunkLeads.TryGetValue(chunkTurn, out var lines))
                    chunkLeads[chunkTurn] = lines = [maas.Data.PackedMemories.SaidBefore];
                lines.Add(maas.Data.PackedMemories.Said(when, user, maas.Data.ChunkRechunking.Cut(JsonKinds.PythonText(turn["prompt"]))));
                lines.Add(maas.Data.PackedMemories.Side(assistant, maas.Data.ChunkRechunking.Cut(JsonKinds.PythonText(turn["response"]))));
                continue;
            }
            leading.Add(maas.Data.PackedMemories.Said(when, user, JsonKinds.PythonText(turn["prompt"])));
            leading.Add(maas.Data.PackedMemories.Side(assistant, JsonKinds.PythonText(turn["response"])));
            if ((JsonKinds.StringOrNull(turn["precedes"]) ?? string.Empty).Length > 0)
                continue;
            memories.Add((Similarity(turn["packScore"]), maas.Data.PackedMemories.TranscriptKind, leading, 0));
            leading = [];
        }
        if (leading.Count > 0)
            memories.Add((null, maas.Data.PackedMemories.TranscriptKind, leading, 0));
        foreach (var chunk in chunks ?? [])
        {
            var lines = new List<string> { maas.Data.PackedMemories.Chunk(chunk.Said is { } at ? FormatRecalledDatetime(at.ToString("o", CultureInfo.InvariantCulture), timeZone) : "undated", chunk.Chunk) };
            if (chunkLeads.Remove(chunk.TurnId, out var before))
                lines.AddRange(before);
            memories.Add((chunk.Similarity, chunk.Kind, lines, chunk.PromptChunk));
        }
        // Each memory's place, kind and stamp lead its first line, "#1, Preference (202612061706): …", the fewest tokens that still say what and when.
        var ranked = memories.Select((memory, index) => (memory, index))
            .OrderBy(item => item.memory.PromptChunk).ThenByDescending(item => item.memory.Score ?? double.MinValue).ThenBy(item => item.index)
            .Select((item, place) => (item.memory.PromptChunk, Block: string.Join("\n", item.memory.Lines.Select((line, at) => at == 0 ? maas.Data.PackedMemories.HeadingOf(place + 1, item.memory.Kind) + " " + line : line)))).ToList();
        if (promptChunks is { Count: > 1 })
        {
            // A chunk nothing was recalled for is still set out, so it is still responded to.
            blocks.Add(maas.Data.PackedMemories.EachHeader);
            blocks.AddRange(ranked.Where(memory => memory.PromptChunk == 0).Select(memory => memory.Block));
            for (int number = 1; number <= promptChunks.Count; number++)
            {
                blocks.Add(maas.Data.PackedMemories.PromptChunkLine(number, promptChunks[number - 1]));
                blocks.AddRange(ranked.Where(memory => memory.PromptChunk == number).Select(memory => memory.Block));
            }
        }
        else
        {
            if (memories.Count > 0)
                blocks.Add(maas.Data.PackedMemories.Header);
            blocks.AddRange(ranked.Select(memory => memory.Block));
        }
        // What was recalled first, then the instructions, then the prompt last, as long-context practice puts the question after its material.
        if (heads.Count > 0)
            blocks.Add(string.Join("\n", heads));
        blocks.Add(prompt);

        return string.Join("\n\n", blocks);
    }

    // The instructions in force on one line right after the prompt, so each is read before any memory and the label is sent once:
    // decision-instructions-are-packed-into-every-prompt
    public const string InstructionsLabel = maas.Data.PackedInstructions.Label;

    public static IEnumerable<string> InstructionParts(IEnumerable<string>? instructions)
    {
        var said = (instructions ?? []).Select(OneLine).Where(text => text.Length > 0).ToArray();
        return said.Length == 0 ? [] : [InstructionsLabel + string.Join(maas.Data.PackedInstructions.Separator, said)];
    }

    // A prompt that carries no memory still carries the instructions, so an arm answered without Enrich is told the same things.
    public static string WithInstructions(string prompt, IEnumerable<string>? instructions)
        => PackPrompt(prompt, null, null, "", instructions);

    // get_instructions, private, no route and no tool: the instructions in force, in the order packed; a failed read packs none and says why.
    // decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    // Everyone's and the asking person's own; with no person named, everyone's alone.
    public static Task<(IReadOnlyList<string> Texts, string? Error)> GetInstructionsAsync(QueryRows kusto, string userId, CancellationToken cancellationToken)
        => ReadColumnOrReasonAsync(kusto, maas.Data.InstructionTable.ForQuery(userId), "Text", cancellationToken);

    // parse_nouns, private, no route and no tool: a text's nouns, each once, in the order said; a failed read finds none and says why.
    // decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    public static async Task<(IReadOnlyList<string> Nouns, string? Error)> ParseNounsAsync(QueryRows kusto, string text, CancellationToken cancellationToken)
    {
        var (nouns, _, error) = await ParseNounSharesAsync(kusto, text, cancellationToken).ConfigureAwait(false);
        return (nouns, error);
    }

    // The same read with each noun's Noun Share, 1 for a noun no lexicon reports on, so recall weighs a word by how sure the lexicons are it is one.
    public static async Task<(IReadOnlyList<string> Nouns, IReadOnlyDictionary<string, double> Shares, string? Error)> ParseNounSharesAsync(
        QueryRows kusto, string text, CancellationToken cancellationToken)
    {
        var shares = new Dictionary<string, double>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
            return ([], shares, null);
        try
        {
            var nouns = new List<string>();
            foreach (var row in await kusto(maas.Data.RecallQueries.ParseNouns(text), cancellationToken).ConfigureAwait(false))
            {
                string noun = JsonKinds.PythonText(row["Noun"]).Trim();
                if (noun.Length == 0 || shares.ContainsKey(noun))
                    continue;
                nouns.Add(noun);
                shares[noun] = JsonKinds.TryReadPythonFloat(row["NounShare"], out double share) ? share : 1.0;
            }
            return (nouns, shares, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], shares, ExceptionText.Of(exception));
        }
    }

    // check_cache, private, no route and no tool: each text's cached vector, a text the cache does not hold left out; a failed read finds
    // none and says why, so the caller embeds them all. decision-one-embedding-cache-for-every-text
    public static async Task<(IReadOnlyDictionary<string, List<double>> Vectors, string? Error)> CheckCacheAsync(QueryRows kusto, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var asked = texts.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.Ordinal).ToArray();
        if (asked.Length == 0)
            return (new Dictionary<string, List<double>>(StringComparer.Ordinal), null);
        try
        {
            return (maas.Data.TextCache.ReadVectors(await kusto(maas.Data.TextCache.CheckQuery(asked), cancellationToken).ConfigureAwait(false)), null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return (new Dictionary<string, List<double>>(StringComparer.Ordinal), ExceptionText.Of(exception));
        }
    }

    // append_cache, private, no route and no tool: the new vectors sent to the records hub, where EntityVectors' policy only lands them; a failed
    // send says why, and the vectors are simply made again next time.
    public static async Task<string?> AppendCacheAsync(
        Func<IReadOnlyList<byte[]>, CancellationToken, Task> send, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)> vectors, DateTimeOffset created, CancellationToken cancellationToken)
    {
        if (vectors.Count == 0)
            return null;
        try
        {
            await send(vectors.Select(vector => maas.Data.SendEvent.Encode(new maas.Data.EntityVectorRecord(vector.Text, vector.Vector, created), maas.Data.SendEvent.EntityVectorKind)).ToArray(), cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ExceptionText.Of(exception);
        }
    }

    // parse_locations, private, no route and no tool: each place a text names, as said, with the place GeoNames calls it; a failed read finds
    // none and says why. decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    public static async Task<(IReadOnlyList<(string Name, string Location)> Places, string? Error)> ParseLocationsAsync(QueryRows kusto, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return ([], null);
        try
        {
            var rows = await kusto(maas.Data.RecallQueries.ParseLocations(text), cancellationToken).ConfigureAwait(false);
            return (rows.Select(row => (Name: JsonKinds.PythonText(row["Name"]).Trim().ToLowerInvariant(), Location: JsonKinds.PythonText(row["Location"]).Trim().ToLowerInvariant()))
                .Where(place => place.Name.Length > 0)
                .GroupBy(place => place.Name, StringComparer.Ordinal)
                .Select(group => (group.Key, group.Select(place => place.Location).Max(StringComparer.Ordinal) ?? string.Empty)).ToArray(), null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], ExceptionText.Of(exception));
        }
    }

    // The one shape get_instructions and parse_nouns share: one column of a read, trimmed and blanks dropped, or none and the reason the read failed.
    private static async Task<(IReadOnlyList<string> Values, string? Error)> ReadColumnOrReasonAsync(QueryRows kusto, string query, string column, CancellationToken cancellationToken)
    {
        try
        {
            var rows = await kusto(query, cancellationToken).ConfigureAwait(false);
            return (rows.Select(row => JsonKinds.PythonText(row[column]).Trim()).Where(value => value.Length > 0).ToArray(), null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return ([], ExceptionText.Of(exception));
        }
    }

    // query_chunks, private, no route and no tool: by words and by chunk, every chunk of the person scored by the prompt's words and by the whole
    // prompt; none, and why, when the read fails. decision-recall-is-one-list-of-transcripts-and-chunks
    private static async Task<(IReadOnlyList<maas.Data.ChunkCandidate> Chunks, IReadOnlyDictionary<string, double> PromptTurns, string? Error)> QueryChunksAsync(
        string prompt, IReadOnlyList<double> promptVector, IReadOnlyList<maas.Data.PromptWord> words, double rarityBar, double eveWeight, string userId, string currentTurnId,
        QueryRows kusto, EnrichClock clock, CancellationToken cancellationToken, IReadOnlyList<IReadOnlyList<double>>? promptChunkVectors = null)
    {
        var none = (IReadOnlyDictionary<string, double>)new Dictionary<string, double>(StringComparer.Ordinal);
        if (promptVector.Count == 0)
            return ([], none, "the prompt has no vector");
        long started = clock.Start(StepQueryChunks);
        try
        {
            // The whole prompt is matched against chunks alone; no turn is read by its vectors. decision-recall-reads-chunks-alone
            var chunks = maas.Data.ChunkRecall.ReadPile(await kusto(maas.Data.ChunkRecall.Pile(promptVector, words, userId, currentTurnId, rarityBar, prompt, promptChunkVectors), cancellationToken).ConfigureAwait(false));
            clock.Mark(StepQueryChunks, started, new JsonObject { ["chunks"] = chunks.Count });
            return (chunks, none, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The cluster's own words are the reason; "answered 400" alone says nothing a round can act on.
            // Every read's failure is made under the words' step, so this one is named for the read it was.
            string reason = exception is EnrichFailure failure
                ? $"{StepQueryChunks}: {failure.FailureMessage} {JsonKinds.Truncate(failure.Detail ?? string.Empty, 300)}".TrimEnd()
                : ExceptionText.Of(exception);
            clock.Mark(StepQueryChunks, started, new JsonObject { ["chunks"] = 0, ["error"] = reason });
            return ([], none, reason);
        }
    }

    // The recall list packed: the words' Word Score of each ranked turn and the prompt's closeness to each turn and chunk, one list, the best Cap of
    // it packed; each packed transcript with its turns before, in the order they were said, and the transcripts it passed over as cut.
    public static (List<JsonObject> Packed, List<JsonObject> Cut, List<maas.Data.RecalledChunk> Chunks, int LeadIns, JsonArray NotPacked) PackList(
        PackRead read, IReadOnlyList<maas.Data.ChunkCandidate> chunkCandidates, IReadOnlyDictionary<string, double> promptTurns)
    {
        var candidates = read.SimilarCandidates.Concat(read.Packed.Where(turn => (JsonKinds.StringOrNull(turn["precedes"]) ?? string.Empty).Length == 0))
            .GroupBy(turn => JsonKinds.StringOrNull(turn["turnId"]) ?? string.Empty, StringComparer.Ordinal)
            .Where(group => group.Key.Length > 0)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var entries = new List<maas.Data.RecallEntry>();
        foreach (string turnId in PacksTranscripts ? candidates.Keys.Concat(promptTurns.Keys).Distinct(StringComparer.Ordinal) : [])
        {
            double? wordScore = null;
            string wordsBy = string.Empty;
            if (candidates.TryGetValue(turnId, out var turn) && turn["terms"] is JsonArray terms && Similarity(turn["wordSum"]) is double wordSum)
            {
                var weighed = terms.OfType<JsonObject>()
                    .Select(term => (Noun: JsonKinds.PythonText(term["word"]).Trim(), Similarity: Similarity(term["similarity"]) ?? 0, Weight: Similarity(term["weight"]) ?? 0))
                    .ToList();
                double whole = weighed.GroupBy(term => term.Noun, StringComparer.Ordinal).Sum(group => group.Max(term => term.Weight));
                // Each part was rounded before it was added, so the sum can pass the whole by a hair; a Word Score is never more than 1.
                wordScore = whole > 0 ? Math.Round(Math.Min(1, wordSum / whole), 4) : 0;
                wordsBy = maas.Data.RecallList.WordsBy(weighed.Select(term => (term.Noun, term.Similarity)));
            }
            entries.Add(maas.Data.RecallList.Transcript(turnId, wordScore, wordsBy, promptTurns.TryGetValue(turnId, out double close) ? close : null));
        }
        var nouns = read.Words.Where(word => word.Embedding is JsonArray { Count: > 0 }).Select(word => word.Noun).ToList();
        IReadOnlyList<maas.Data.RecallEntry> Scored(IReadOnlyList<maas.Data.ChunkCandidate> pile, IEnumerable<string> words)
        {
            var weights = maas.Data.RecallList.ChunkWeights(pile, words.Concat(maas.Data.ChunkRecall.SubjectWords(pile)), read.RarityBar, read.NounShares);
            return pile.Select(chunk => maas.Data.RecallList.Chunk(chunk, weights)).ToList();
        }
        maas.Data.RecallPacked packed;
        if (read.PromptChunks.Count > 1)
        {
            var said = maas.Data.RecallList.WordsOfEach(read.PromptChunks, nouns.Concat(chunkCandidates.SelectMany(chunk => chunk.Terms).Select(term => term.Noun)));
            var names = maas.Data.RecallList.NamesSomething(read.PromptChunks, nouns);
            packed = maas.Data.RecallList.PackSum(said.Select((words, index) => names[index]
                    ? Scored(maas.Data.RecallList.For(chunkCandidates, index, words), nouns.Where(words.Contains))
                    : (IReadOnlyList<maas.Data.RecallEntry>)Array.Empty<maas.Data.RecallEntry>()).ToList(),
                chunkCandidates, read.Threshold, read.Cap, read.PromptChunks);
        }
        else
        {
            entries.AddRange(Scored(chunkCandidates, nouns));
            packed = maas.Data.RecallList.Pack(entries, chunkCandidates, read.Threshold, maas.Data.RecallList.Places(read.PromptChunks, read.Cap));
        }

        JsonObject TurnOf(string turnId, string reason)
        {
            var turn = candidates.TryGetValue(turnId, out var known) ? (JsonObject)known.DeepClone()
                : read.Said.TryGetValue(turnId, out var said) ? new JsonObject
                {
                    ["turnId"] = said.TurnId,
                    ["timestamp"] = said.TimestampText,
                    ["dateTime"] = said.TimestampText,
                    ["prompt"] = said.Prompt,
                    ["response"] = said.Response,
                }
                : new JsonObject { ["turnId"] = turnId };
            turn["packReason"] = reason;
            return turn;
        }
        var packedTurns = new List<JsonObject>();
        var packedIds = new HashSet<string>(StringComparer.Ordinal);
        int leadIns = 0;
        var byEntry = packed.Entries.Where(item => item.Packed && !item.Entry.IsChunk).ToDictionary(item => item.Entry.TurnId, item => item.Entry, StringComparer.Ordinal);
        foreach (string turnId in packed.TurnIds)
        {
            foreach (var (before, _) in maas.Data.RankTurns.WalkBack(turnId, read.Said, read.TurnsBefore).Reverse())
            {
                if (!packedIds.Add(before))
                    continue;
                var leadIn = TurnOf(before, maas.Data.PrecedingPairs.Reason(turnId));
                leadIn["precedes"] = turnId;
                leadIn["packScore"] = string.Empty;
                packedTurns.Add(leadIn);
                leadIns++;
            }
            if (packedIds.Add(turnId))
            {
                var entry = byEntry[turnId];
                var turn = TurnOf(turnId, entry.By);
                turn["packScore"] = entry.Score.ToString("0.0000", CultureInfo.InvariantCulture);
                turn["packWordScore"] = entry.WordScore;
                turn["packPromptScore"] = entry.PromptScore;
                packedTurns.Add(turn);
            }
        }
        // A Bronze chunk no Silver covers yet goes with the two turns said before its own. decision-an-unrefined-chunk-carries-its-turns-before
        foreach (var chunk in packed.Chunks.Where(recalled => recalled.Unrefined && recalled.Tier == maas.Data.ChunkTiers.Bronze))
        {
            foreach (var (before, _) in maas.Data.RankTurns.WalkBack(chunk.TurnId, read.Said, maas.Data.ChunkRechunking.TurnsBefore).Reverse())
            {
                if (!packedIds.Add(before))
                    continue;
                var leadIn = TurnOf(before, maas.Data.PrecedingPairs.Reason(chunk.TurnId));
                leadIn["precedes"] = chunk.TurnId;
                leadIn["precedesChunk"] = true;
                leadIn["packScore"] = string.Empty;
                packedTurns.Add(leadIn);
                leadIns++;
            }
        }
        var cut = packed.Entries.Where(item => !item.Packed && !item.Entry.IsChunk && item.Entry.Score >= read.Threshold)
            .Select(item => TurnOf(item.Entry.TurnId, $"{item.Entry.By}; {item.Why}"))
            .ToList();
        // The next few after what was packed, transcripts and chunks alike, each with both its scores and why it was left out, so a reader sees
        // what just missed and by how much.
        var chunkText = chunkCandidates.GroupBy(chunk => (chunk.TurnId, chunk.Position)).ToDictionary(group => group.Key, group => group.First());
        var notPacked = new JsonArray(packed.Entries.Where(item => !item.Packed).Take(MostNotPackedShown).Select(item =>
        {
            bool isChunk = item.Entry.IsChunk;
            var chunk = isChunk && chunkText.TryGetValue((item.Entry.TurnId, item.Entry.Position!.Value), out var listed) ? listed : null;
            string text = chunk?.Chunk ?? (read.Said.TryGetValue(item.Entry.TurnId, out var saidTurn) ? saidTurn.Prompt : string.Empty);
            string when = chunk?.Said?.ToString("o", CultureInfo.InvariantCulture) ?? (read.Said.TryGetValue(item.Entry.TurnId, out var timedTurn) ? timedTurn.TimestampText : string.Empty);
            return (JsonNode?)new JsonObject
            {
                ["kind"] = isChunk ? "chunk" : "transcript",
                ["said"] = when,
                ["text"] = maas.Data.PackedMemories.OneLine(text),
                ["score"] = item.Entry.Score,
                ["wordScore"] = item.Entry.WordScore,
                ["promptScore"] = item.Entry.PromptScore,
                ["equation"] = item.Entry.Equation,
                ["why"] = item.Why,
            };
        }).ToArray());
        return (packedTurns, cut, packed.Chunks.ToList(), leadIns, notPacked);
    }

    // How many of the memories that just missed are kept with a Packed Prompt, never sent to the model: enough to see where a list stopped short.
    public const int MostNotPackedShown = 10;

    // Recall finds and packs a turn's summary and its chunks, never the whole transcript: a summary names what was said in a fraction of the
    // tokens, and the transcript stays the record behind it. decision-recall-packs-chunks-not-transcripts
    public const bool PacksTranscripts = false;

    // Line breaks and runs of space inside an instruction or a speaker's name become one space, so each stays on its line.
    public static string OneLine(string? text)
        => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // One query against Data Explorer, returning the PrimaryResult rows or throwing.
    public delegate Task<IReadOnlyList<JsonObject>> QueryRows(string query, CancellationToken cancellationToken);

    // The prompt's vector through the same cache enrich_prompt uses, check_cache, embed_text on a miss, then append_cache, so the desktop and
    // Claude embed a prompt once between them; a cache that fails is noted and the turn goes on. decision-one-embedding-cache-for-every-text
    // Each Prompt Chunk's vector is made in the same call, the whole prompt's first; a chunk that got none is empty and is matched by its words alone.
    private static async Task<IReadOnlyList<List<double>>> EmbedAsync(
        string original, IReadOnlyList<string> promptChunks, QueryRows kusto, EmbedTexts embed, Action<string, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)>>? keep, EnrichClock clock, CancellationToken cancellationToken)
    {
        long started = clock.Start(StepEmbed);
        string[] texts = promptChunks.Count > 1 ? [original, .. promptChunks] : [original];
        var (cached, cacheError) = await CheckCacheAsync(kusto, texts, cancellationToken).ConfigureAwait(false);
        var known = cached.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var fresh = texts.Where(text => !known.ContainsKey(text)).Distinct(StringComparer.Ordinal).ToArray();
        List<List<double>> Vectors() => texts.Select(text => known.TryGetValue(text, out var vector) ? vector : []).ToList();
        if (fresh.Length == 0)
        {
            clock.Mark(StepEmbed, started, new JsonObject { ["dimensions"] = known[original].Count, ["call"] = CheckCacheCall, ["source"] = "cached", ["promptChunks"] = promptChunks.Count });
            return Vectors();
        }

        var made = new List<(string Text, IReadOnlyList<double> Vector)>();
        try
        {
            var embedded = await embed(fresh, cancellationToken).ConfigureAwait(false);
            for (int index = 0; index < fresh.Length; index++)
            {
                var answer = index < embedded.Count ? embedded[index] : null;
                if (fresh[index] == original)
                    known[original] = ReadEmbedding(answer);
                else if (answer?.Vector is { Count: > 0 } vector)
                    known[fresh[index]] = vector;
                else
                    continue;
                made.Add((fresh[index], known[fresh[index]]));
            }
        }
        catch (EnrichFailure)
        {
            throw;
        }
        catch (Exception error) when (!IsCallerCancellation(error, cancellationToken))
        {
            throw new EnrichFailure(StepEmbed, "embed_text could not embed the prompt: " + error.Message);
        }

        clock.Mark(StepEmbed, started, new JsonObject { ["dimensions"] = known[original].Count, ["call"] = EmbedPromptCall, ["source"] = fresh.Contains(original) ? "embedded" : "cached", ["cacheError"] = cacheError, ["promptChunks"] = promptChunks.Count });
        keep?.Invoke(StepEmbed, made);
        return Vectors();
    }

    // The prompt's nouns and places from parse_nouns and parse_locations, the same functions enrich_prompt calls, read at once; a word both find
    // is a place, until the winnowing after parsing decides it.
    private static async Task<(List<(string Noun, string Kind, string Location)> Terms, IReadOnlyDictionary<string, double> Shares, IReadOnlyDictionary<string, string> Fixes)> ParsePromptAsync(
        string original, string userId, QueryRows kusto, EnrichClock clock, CancellationToken cancellationToken)
    {
        long started = clock.Start(StepParse);
        // The parse reads the prompt with its spelling corrected; the Transcript keeps it as typed.
        var (corrected, fixes, correctError, own) = await CorrectPrompt.CorrectAsync(original, kusto, cancellationToken, userId).ConfigureAwait(false);
        var nounsRead = ParseNounSharesAsync(kusto, corrected, cancellationToken);
        var placesRead = ParseLocationsAsync(kusto, corrected, cancellationToken);
        var (places, placeError) = await placesRead.ConfigureAwait(false);
        var (nouns, shares, nounError) = await nounsRead.ConfigureAwait(false);
        if (nounError is not null)
            throw new EnrichFailure(StepParse, "parse_nouns failed: " + nounError);
        if (placeError is not null)
            throw new EnrichFailure(StepParse, "parse_locations failed: " + placeError);

        // A word of the person's own dictionary is something they talk about, though no lexicon calls it a noun.
        var terms = MergeParsed([.. nouns, .. own], places);

        string query = maas.Data.RecallQueries.ParseNouns(corrected) + "\n\n" + maas.Data.RecallQueries.ParseLocations(corrected);
        var parsed = CorrectPrompt.Detail(corrected, fixes, correctError);
        parsed["terms"] = new JsonArray(terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).Select(noun => (JsonNode?)noun).ToArray());
        parsed["query"] = query.Length > 4000 ? query[..4000] + "…" : query;
        clock.Mark(StepParse, started, parsed);
        // A place is a place whatever the lexicons call its name, so it counts whole, kept as a noun too or not.
        var placeWords = terms.Where(term => term.Location.Length > 0).Select(term => term.Noun).ToHashSet(StringComparer.Ordinal);
        var nounsOnly = terms.Where(term => term.Location.Length == 0 && !placeWords.Contains(term.Noun)).Select(term => term.Noun).ToList();
        var known = nounsOnly.Where(noun => shares.ContainsKey(noun)).Distinct(StringComparer.Ordinal).ToDictionary(noun => noun, noun => shares[noun], StringComparer.Ordinal);
        // What a question asks for is weighed down, so recall looks for what it is about. decision-a-question-is-about-its-owner-not-what-it-asks-for
        var nounShares = maas.Data.AskedFor.Weighed(corrected, nounsOnly, known);
        return (terms, nounShares, fixes);
    }

    // parse_nouns' nouns and the prompt's places as one list, a word both find kept as both, since recall counts a word once at its best score.
    // decision-recall-is-a-scored-pile
    public static List<(string Noun, string Kind, string Location)> MergeParsed(IReadOnlyList<string> nouns, IReadOnlyList<(string Name, string Location)> found)
    {
        var places = found.Select(place => (Noun: place.Name, place.Location)).Where(place => place.Noun.Length > 0)
            .GroupBy(place => place.Noun, StringComparer.Ordinal)
            .Select(group => (Noun: group.Key, Location: group.Select(place => place.Location).Max(StringComparer.Ordinal) ?? string.Empty));
        return nouns.Distinct(StringComparer.Ordinal).Select(noun => (noun, maas.Data.TranscriptEntities.NounKind, string.Empty))
            .Concat(places.Select(place => (place.Noun, maas.Data.TranscriptEntities.LocationKind, place.Location)))
            .ToList();
    }

    // A recall read that fails is the step's failure, named for what it was reading, so the Test box says which read and why.
    private static async Task<IReadOnlyList<JsonObject>> AsStepFailureAsync(Func<Task<IReadOnlyList<JsonObject>>> read, string step, string what, CancellationToken cancellationToken)
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (EnrichFailure error)
        {
            throw new EnrichFailure(step, $"{what} failed: " + error.FailureMessage, error.Detail);
        }
        catch (Exception error) when (!IsCallerCancellation(error, cancellationToken))
        {
            throw new EnrichFailure(step, $"{what} failed: " + error.Message);
        }
    }

    // What the Test box shows a step called, since an embedding is a call and not a query.
    public const string EmbedPromptCall = "embed_text(prompt)";
    // How long a finished pack waits for the prompt's vector, which recall needs, before answering with no memories and saying why.
    public static readonly TimeSpan PromptVectorLimit = TimeSpan.FromSeconds(5);
    public const string CheckCacheCall = "check_cache(prompt)";
    public const string EmbedWordsCall = "embed_text(nouns)";

    // Each word's vector through the cache every text shares, check_cache for the words it holds and embed_text for the rest, which append_cache
    // then holds, in the order the parse found them; a word with no vector carries the reason. decision-one-embedding-cache-for-every-text
    private static async Task<IReadOnlyList<maas.Data.PromptWord>> EmbedWordsAsync(
        IReadOnlyList<(string Noun, string Kind)> terms, QueryRows kusto, EmbedTexts embed, Action<string, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)>>? keep,
        EnrichClock clock, CancellationToken cancellationToken)
    {
        long started = clock.Start(StepEmbedWords);
        var nouns = terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).ToArray();
        var (cached, cacheError) = await CheckCacheAsync(kusto, nouns, cancellationToken).ConfigureAwait(false);
        var known = cached.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var fresh = nouns.Where(noun => !known.ContainsKey(noun)).ToArray();
        var made = new List<(string Text, IReadOnlyList<double> Vector)>();
        try
        {
            if (fresh.Length > 0)
            {
                var embedded = await embed(fresh, cancellationToken).ConfigureAwait(false);
                for (int index = 0; index < fresh.Length; index++)
                {
                    if (embedded[index].Vector is { Count: > 0 } vector)
                    {
                        known[fresh[index]] = vector;
                        made.Add((fresh[index], vector));
                    }
                    else
                        refused[fresh[index]] = embedded[index].Refusal;
                }
            }
        }
        catch (EnrichFailure error)
        {
            throw new EnrichFailure(StepEmbedWords, "Embedding the prompt's words failed: " + error.FailureMessage, error.Detail);
        }
        catch (Exception error) when (!IsCallerCancellation(error, cancellationToken))
        {
            throw new EnrichFailure(StepEmbedWords, "Embedding the prompt's words failed: " + error.Message);
        }

        var words = terms.Select(term => new maas.Data.PromptWord(term.Noun, term.Kind,
            known.TryGetValue(term.Noun, out var vector) ? new JsonArray(vector.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()) : new JsonArray(),
            refused.TryGetValue(term.Noun, out var reason) ? reason : string.Empty)).ToList();
        clock.Mark(StepEmbedWords, started, new JsonObject
        {
            ["embedded"] = words.Count(word => word.Embedding is JsonArray { Count: > 0 }),
            ["cached"] = nouns.Length - fresh.Length,
            ["call"] = EmbedWordsCall,
            ["cacheError"] = cacheError,
        });
        keep?.Invoke(StepEmbedWords, made);
        return words;
    }

    private static bool IsCallerCancellation(Exception error, CancellationToken cancellationToken)
        => error is OperationCanceledException && cancellationToken.IsCancellationRequested;

    // RankTurns' rows as Enrich's record: the prompt's nouns, each with the vector embed_text gave it, the turns closest to them, the turns packed in
    // RankTurns' order with the turns before each just ahead of it, earliest first, and those cut by the cap, each saying why.
    public sealed record PackRead(
        List<string> Nouns, List<JsonObject> NounEmbeddings, List<JsonObject> SimilarCandidates,
        double Threshold, int Cap, double EveWeight, List<JsonObject> Packed, List<JsonObject> Cut, int LeadIns)
    {
        // How many turns before each packed one RankTurns walked back, as it read the setting, so the record says what the turn packed with.
        public int TurnsBefore { get; init; } = maas.Data.RecallPrecedingTurns.Default;

        // The prompt's words parse_locations found as places, each with the place GeoNames matched, so the record says them apart from the nouns.
        public IReadOnlyList<(string Name, string Location)> Places { get; init; } = [];

        // What the recall list needs beside the ranked turns: the prompt's words with their vectors, the user's turns to pack and walk back from,
        // and the rarity bar the chunks are weighed with.
        public IReadOnlyList<maas.Data.PromptWord> Words { get; init; } = [];
        public IReadOnlyDictionary<string, double> NounShares { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);
        public IReadOnlyDictionary<string, maas.Data.SaidTurn> Said { get; init; } = new Dictionary<string, maas.Data.SaidTurn>(StringComparer.Ordinal);

        // The turns whose answer was taken back, so no chunk that stands on them alone is packed.
        public IReadOnlySet<string> Replaced { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        // The prompt's chunks with their spelling corrected as the parse read them, so each noun is found in the chunk that said it.
        public IReadOnlyList<string> PromptChunks { get; init; } = [];
        public double RarityBar { get; init; } = maas.Data.RecallRankSetting.RarityBar.Default;
    }

    public static PackRead ReadPack(IEnumerable<JsonObject?>? rows)
    {
        var all = (rows ?? []).OfType<JsonObject>().ToList();
        var first = all.FirstOrDefault();
        double? Number(JsonObject? row, string name) => row is not null && JsonKinds.TryReadPythonFloat(row[name], out double value) ? value : null;
        string Text(JsonObject row, string name) => JsonKinds.PythonText(row[name]).Trim();
        List<string> Words(JsonObject? row, string name)
            => row?[name] is JsonArray words ? words.Select(word => JsonKinds.PythonText(word).Trim()).Where(word => word.Length > 0).ToList() : [];

        double threshold = Number(first, "Bar") ?? maas.Data.RecallSimilarity.Default;
        int cap = Math.Max(1, (int)Math.Round(Number(first, "Cap") ?? maas.Data.RecallPackedTurns.Default, MidpointRounding.ToEven));
        double eveWeight = Number(first, "EveWeight") ?? maas.Data.RecallEveWeight.Default;
        int turnsBefore = (int)Math.Round(Number(first, "Before") ?? maas.Data.RecallPrecedingTurns.Default, MidpointRounding.ToEven);

        var nounRows = all.Where(row => Text(row, "Outcome") == maas.Data.PackFunction.NounOutcome).ToList();
        var nounEmbeddings = nounRows.Select(row => new JsonObject
        {
            ["noun"] = Text(row, "Noun"),
            ["embedding"] = row["Embedding"] is JsonArray vector ? vector.DeepClone() : new JsonArray(),
            ["embeddingError"] = Text(row, "EmbeddingError"),
        }).ToList();
        var turnRows = all.Except(nounRows).ToList();

        JsonObject Turn(JsonObject row) => new()
        {
            ["turnId"] = Text(row, "TurnId"),
            ["timestamp"] = Text(row, "Timestamp"),
            ["dateTime"] = Text(row, "Timestamp"),
            ["prompt"] = JsonKinds.PythonText(row["Prompt"]),
            ["response"] = JsonKinds.PythonText(row["Response"]),
        };
        JsonObject MeaningTurn(JsonObject row)
        {
            var turn = Turn(row);
            turn["noun"] = Text(row, "Noun");
            turn["similarity"] = Similarity(row["Similarity"]);
            turn["promptSimilarity"] = Similarity(row["PromptSimilarity"]);
            turn["responseSimilarity"] = Similarity(row["ResponseSimilarity"]);
            // How RankTurns ranked it, so Run and the prompt bubble can show each word's score, its share and weight, and the Word Sum it ranked by.
            turn["hits"] = Number(row, "Hits") is double hits ? (int)hits : null;
            turn["sentenceSimilarity"] = Similarity(row["SentenceSimilarity"]);
            turn["coverage"] = Similarity(row["Coverage"]);
            turn["wordSum"] = Similarity(row["WordSum"]);
            turn["terms"] = new JsonArray((row["Terms"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(term => (JsonNode?)new JsonObject
            {
                ["word"] = JsonKinds.PythonText(term["Word"]).Trim(),
                ["similarity"] = Similarity(term["Similarity"]),
                ["match"] = JsonKinds.PythonText(term["Match"]).Trim(),
                ["matched"] = JsonKinds.PythonText(term["Matched"]).Trim(),
                ["lane"] = JsonKinds.PythonText(term["Lane"]).Trim(),
                ["share"] = Similarity(term["Share"]),
                ["weight"] = JsonKinds.TryReadPythonFloat(term["Weight"], out double weight) ? (JsonNode?)weight : null,
            }).ToArray());
            return turn;
        }

        // One row per turn chosen, and one per turn before; a turn before can also be chosen in its own right.
        var chosen = turnRows.Where(row => Text(row, "Precedes").Length == 0).GroupBy(row => Text(row, "TurnId"), StringComparer.Ordinal).Select(group => group.First()).ToList();

        var similarCandidates = chosen.Where(row => Number(row, "MeaningRank") is not null && Similarity(row["Similarity"]) is not null)
            .OrderBy(row => Number(row, "MeaningRank")).Take(MaxSimilarCandidates)
            .Select(row =>
            {
                var turn = MeaningTurn(row);
                turn["packed"] = Text(row, "Outcome") == maas.Data.PackOutcome.Packed;
                return turn;
            }).ToList();

        var leadIns = turnRows.Where(row => Text(row, "Precedes").Length > 0)
            .GroupBy(row => Text(row, "Precedes"), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group
                .GroupBy(row => Text(row, "TurnId"), StringComparer.Ordinal).Select(same => same.First())
                .OrderByDescending(row => Number(row, "Hop") ?? 0)
                .Select(row =>
                {
                    var turn = Turn(row);
                    turn["precedes"] = group.Key;
                    turn["packScore"] = string.Empty;
                    turn["packReason"] = maas.Data.PrecedingPairs.Reason(group.Key);
                    return turn;
                }).ToList(), StringComparer.Ordinal);

        var packed = new List<JsonObject>();
        var cut = new List<JsonObject>();
        int before = 0;
        // A turn is packed once: one recalled in its own right and also the turn before another goes in at its first place.
        var packedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in chosen.Where(row => Number(row, "PackOrder") is not null).OrderBy(row => Number(row, "PackOrder")))
        {
            var turn = Explained(MeaningTurn(row), threshold);
            if (Text(row, "Outcome") == maas.Data.PackOutcome.Cut)
            {
                turn["packReason"] = turn["packReason"]!.GetValue<string>() + $"; cut, because only the first {cap} recalled turn(s) are packed";
                cut.Add(turn);
                continue;
            }
            if (leadIns.TryGetValue(Text(row, "TurnId"), out var ahead))
            {
                foreach (var leadIn in ahead.Where(leadIn => packedIds.Add(JsonKinds.StringOrNull(leadIn["turnId"]) ?? string.Empty)))
                {
                    packed.Add((JsonObject)leadIn.DeepClone());
                    before++;
                }
            }
            if (packedIds.Add(Text(row, "TurnId")))
                packed.Add(turn);
        }

        var nouns = Words(first, "Nouns");
        return new PackRead(nouns.Count > 0 ? nouns : nounEmbeddings.Select(noun => noun["noun"]!.GetValue<string>()).ToList(),
            nounEmbeddings, similarCandidates, threshold, cap, eveWeight, packed, cut, before) { TurnsBefore = turnsBefore };
    }

    // Recall in steps, each a small read of its own, then ranked in C#: the settings, the user's turns, the prompt's words and places at once; the
    // words embedded and the places' turns found at once; the pile for the embedded words; then fnRank.
    // decision-orchestration-lives-in-the-function-app
    private static async Task<(PackRead Read, string Query)> PackAsync(
        string original, string currentTurnId, string userId, QueryRows kusto, EmbedTexts embed, EnrichClock clock, CancellationToken cancellationToken, maas.Data.RecallOverrides? overrides,
        Action<string, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)>>? keep = null)
    {
        async Task<IReadOnlyList<JsonObject>> Read(string step, string query, string what, Func<IReadOnlyList<JsonObject>, JsonObject> detail)
        {
            long started = clock.Start(step);
            var rows = await AsStepFailureAsync(() => kusto(query, cancellationToken), step, what, cancellationToken).ConfigureAwait(false);
            var marked = detail(rows);
            marked["query"] = query.Length > 4000 ? query[..4000] + "…" : query;
            clock.Mark(step, started, marked);
            return rows;
        }
        double? Number(JsonObject row, string name) => JsonKinds.TryReadPythonFloat(row[name], out double value) ? value : null;
        string Text(JsonObject row, string name) => JsonKinds.PythonText(row[name]).Trim();

        var settingsRead = Read(StepSettings, maas.Data.RecallQueries.Settings(overrides), "Reading the recall settings", rows => new JsonObject { ["rows"] = rows.Count });
        var saidRead = Read(StepSaid, maas.Data.RecallQueries.Said(userId, currentTurnId), "Reading the user's turns", rows => new JsonObject { ["turns"] = rows.Count });
        long wordsStarted = clock.Start(StepQuery);
        var (terms, nounShares, fixes) = await ParsePromptAsync(original, userId, kusto, clock, cancellationToken).ConfigureAwait(false);
        var promptPlaces = terms.Where(term => term.Location.Length > 0).Select(term => term.Location).Distinct(StringComparer.Ordinal).ToList();

        var wordsRead = terms.Count == 0 ? Task.FromResult<IReadOnlyList<maas.Data.PromptWord>>([])
            : EmbedWordsAsync(terms.Select(term => (term.Noun, term.Kind)).ToList(), kusto, embed, keep, clock, cancellationToken);
        var placesRead = promptPlaces.Count == 0 ? Task.FromResult<IReadOnlyList<JsonObject>>([])
            : Read(StepLocations, maas.Data.RecallQueries.Places(promptPlaces, userId, currentTurnId), "Finding the turns in the prompt's locations",
                rows => new JsonObject { ["rows"] = rows.Count });

        var settingsRow = (await settingsRead.ConfigureAwait(false)).FirstOrDefault() ?? new JsonObject();
        var settings = new maas.Data.RankSettings(
            Number(settingsRow, "Bar") ?? maas.Data.RecallSimilarity.Default,
            Math.Max(1, (int)Math.Round(Number(settingsRow, "Cap") ?? maas.Data.RecallPackedTurns.Default, MidpointRounding.ToEven)),
            Number(settingsRow, "EveWeight") ?? maas.Data.RecallEveWeight.Default,
            (int)Math.Round(Number(settingsRow, "TurnsBefore") ?? maas.Data.RecallPrecedingTurns.Default, MidpointRounding.ToEven),
            Number(settingsRow, "RarityBar") ?? maas.Data.RecallRankSetting.RarityBar.Default,
            Number(settingsRow, "PackDeviations") ?? maas.Data.RecallRankSetting.PackDeviations.Default);

        var words = (await wordsRead.ConfigureAwait(false)).ToList();
        // The prompt's words as the client reads them, from parsing to the last vector, named as the step that once did both.
        clock.Mark(StepQuery, wordsStarted, new JsonObject
        {
            ["terms"] = new JsonArray(terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).Select(noun => (JsonNode?)noun).ToArray()),
            ["embedded"] = words.Count(word => word.Embedding is JsonArray { Count: > 0 }),
        });
        // No transcript is searched: recall reads chunks alone, so the transcripts' pile is empty.
        // decision-recall-reads-chunks-alone
        string pileQuery = string.Empty;
        IReadOnlyList<JsonObject> pileRows = [];

        var saidRows = await saidRead.ConfigureAwait(false);
        var placeRows = await placesRead.ConfigureAwait(false);
        long ranked = clock.Start(StepSimilar);
        var said = saidRows.Select(row => new maas.Data.SaidTurn(Text(row, "TurnId"),
                DateTimeOffset.TryParse(Text(row, "Timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null,
                Text(row, "Timestamp"), Text(row, "ConversationId"), Text(row, "PreviousTurnId"),
                JsonKinds.PythonText(row["Prompt"]), JsonKinds.PythonText(row["Response"]),
                row["Answered"] is JsonValue answered && answered.TryGetValue(out bool value) ? value : null)
            {
                UserName = Text(row, "UserDisplayName"),
            }).ToList();
        // decision-an-answer-taken-back-is-left-out-when-memory-is-read
        var replaced = maas.Data.ReplacedTurns.Among(said.Select(turn => (turn.TurnId, turn.Timestamp, turn.Prompt, turn.Response)));
        var inputs = new maas.Data.RankInputs(
            words,
            terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).ToList(),
            maas.Data.ReplacedTurns.Without(said, replaced),
            pileRows.Select(row => new maas.Data.PileScore(Text(row, "TurnId"), Text(row, "Match"), Text(row, "Noun"), Text(row, "Matched"),
                Number(row, "Similarity") ?? 0, Number(row, "PromptSimilarity"), Number(row, "ResponseSimilarity"), Text(row, "Lane"))).ToList(),
            placeRows.Where(row => Text(row, "Lane") == "within").Select(row => (Text(row, "TurnId"), Text(row, "Entity"), Text(row, "Within"))).ToList(),
            terms.Where(term => term.Location.Length > 0).Select(term => (term.Noun, term.Location)).ToList(),
            placeRows.Where(row => Text(row, "Lane") == "place").Select(row => (Text(row, "TurnId"), Text(row, "Place"))).ToList(),
            settings) { NounShares = nounShares };
        var read = ReadPack(maas.Data.RankTurns.Rank(inputs)) with
        {
            NounShares = nounShares,
            Places = terms.Where(term => term.Location.Length > 0).Select(term => (term.Noun, term.Location)).ToList(),
            Words = words,
            PromptChunks = maas.Data.ChunkPrompt.Split(original).Select(chunk => CorrectPrompt.Apply(chunk, fixes)).ToList(),
            Said = inputs.Said.GroupBy(turn => turn.TurnId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal),
            Replaced = replaced,
            RarityBar = settings.RarityBar,
            // The bar and the cap are the settings' own, since with no pile RankTurns may rank no turn to carry them.
            Threshold = settings.Bar,
            Cap = settings.Cap,
            EveWeight = settings.EveWeight,
            TurnsBefore = settings.TurnsBefore,
        };
        clock.Mark(StepSimilar, ranked, new JsonObject
        {
            ["turns"] = new JsonArray(read.SimilarCandidates.Take(MaxSimilarTurns).Select(turn => (JsonNode?)turn.DeepClone()).ToArray()),
            ["threshold"] = read.Threshold,
            ["packedCount"] = read.SimilarCandidates.Take(MaxSimilarTurns).Count(turn => JsonKinds.IsTruthy(turn["packed"])),
            ["packedTurnCap"] = read.Cap,
            ["eveWeight"] = read.EveWeight,
        });
        return (read, pileQuery);
    }

    // Throws EnrichFailure carrying the steps that ran.
    public static async Task<JsonObject> EnrichCoreAsync(
        string? prompt,
        IReadOnlyList<JsonObject?>? findings,
        QueryRows? kusto,
        string? currentTurnId = "",
        string? timeZone = "",
        CancellationToken cancellationToken = default,
        string? userId = "",
        maas.Data.RecallOverrides? overrides = null,
        maas.Data.SpeakerNames? speakers = null,
        Func<JsonObject, CancellationToken, Task>? progress = null,
        EmbedTexts? embed = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send = null,
        TimeSpan? promptVectorLimit = null)
    {
        string original = prompt ?? string.Empty;
        string turnId = currentTurnId ?? string.Empty;
        string user = userId?.Trim() ?? string.Empty;
        var clock = new EnrichClock();
        // Every second, which steps have run, which are running and for how long, so a caller can show what Enrich is doing while it does it.
        using var reporting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // The first status is sent before the steps start, so a fast Enrich that finishes before the heartbeat's first beat is still heard starting.
        if (progress is not null)
        {
            try
            {
                await progress(clock.Snapshot(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
        }
        var heartbeat = progress is null ? Task.CompletedTask : Task.Run(async () =>
        {
            try
            {
                while (!reporting.Token.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), reporting.Token).ConfigureAwait(false);
                    await progress(clock.Snapshot(), reporting.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // A caller that stopped listening loses its status, never the turn.
            }
        });
        try
        {
            return await EnrichStepsAsync(original, findings, kusto, embed, timeZone, cancellationToken, user, turnId, overrides, speakers, clock, send, promptVectorLimit ?? PromptVectorLimit).ConfigureAwait(false);
        }
        finally
        {
            reporting.Cancel();
            await heartbeat.ConfigureAwait(false);
            if (progress is not null)
            {
                try
                {
                    await progress(clock.Snapshot(), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    private static async Task<JsonObject> EnrichStepsAsync(
        string original, IReadOnlyList<JsonObject?>? findings, QueryRows? kusto, EmbedTexts? embed, string? timeZone, CancellationToken cancellationToken, string user, string turnId,
        maas.Data.RecallOverrides? overrides, maas.Data.SpeakerNames? speakers, EnrichClock clock, Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send,
        TimeSpan promptVectorLimit)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(original))
                throw new EnrichFailure(StepEmbed, "An empty prompt has nothing to search for.");
            if (kusto is null)
                throw new EnrichFailure(StepEmbed, "The Kusto query transport is not configured.");
            if (embed is null)
                throw new EnrichFailure(StepEmbed, "embed_text is not configured.");
            if (user.Length == 0)
                throw new EnrichFailure(StepQuery, NoUserMessage);

            // get_instructions, the prompt's own vector and recall need nothing from each other, so all three start at once and the call takes as long
            // as recall; a failed instructions read packs none and says why.
            long instructionsStarted = clock.Start(StepInstructions);
            long instructionsEnded = instructionsStarted;
            var instructionsTask = Task.Run(async () =>
            {
                var read = await GetInstructionsAsync(kusto, user, cancellationToken).ConfigureAwait(false);
                // The person's chosen name leads the instructions, so the chat answers to it; a failed read is eve, never a missing turn.
                var named = await ReadColumnOrReasonAsync(kusto, maas.Data.AssistantNames.LatestQuery(user), "Name", cancellationToken).ConfigureAwait(false);
                read = ([maas.Data.AssistantNames.Instruction(maas.Data.AssistantNames.Chosen(named.Values)), .. read.Texts], read.Error);
                instructionsEnded = EnrichClock.Now();
                clock.Mark(StepInstructions, instructionsStarted, new JsonObject { ["instructions"] = read.Texts.Count, ["error"] = read.Error });
                return read;
            }, cancellationToken);
            var promptChunks = maas.Data.ChunkPrompt.Split(original);
            // New vectors are kept beside recall, never before it, since on a new worker opening Event Hub held the search up.
            // decision-a-first-question-waits-for-no-sign-in-and-no-cache-write
            var keeping = new System.Collections.Concurrent.ConcurrentQueue<(string Step, Task<string?> Append)>();
            Action<string, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)>>? keep = send is null ? null
                : (step, made) => keeping.Enqueue((step, AppendCacheAsync(send, made, DateTimeOffset.UtcNow, cancellationToken)));
            var embedTask = Task.Run(() => EmbedAsync(original, promptChunks, kusto, embed, keep, clock, cancellationToken), cancellationToken);
            var pack = Task.Run(() => PackAsync(original, turnId, user, kusto, embed, clock, cancellationToken, overrides, keep), cancellationToken);
            // query_chunks needs the prompt's vector and the words recall embedded, so it waits on both; a read that fails packs no chunks and says why.
            var chunksTask = Task.Run(async () =>
            {
                IReadOnlyList<List<double>> vectors;
                PackRead ranked;
                try
                {
                    vectors = await embedTask.ConfigureAwait(false);
                    ranked = (await pack.ConfigureAwait(false)).Read;
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    return ((IReadOnlyList<maas.Data.ChunkCandidate>)[], (IReadOnlyDictionary<string, double>)new Dictionary<string, double>(StringComparer.Ordinal), (string?)ExceptionText.Of(exception));
                }
                // A Prompt Chunk that names nothing is not searched: its vector is left blank, so the pile scores it 0.
                var names = maas.Data.RecallList.NamesSomething(ranked.PromptChunks, ranked.Words.Where(word => word.Embedding is JsonArray { Count: > 0 }).Select(word => word.Noun));
                var chunkVectors = vectors.Skip(1).Select((vector, index) => index < names.Count && !names[index] ? Array.Empty<double>() : (IReadOnlyList<double>)vector).ToList();
                return await QueryChunksAsync(original, vectors[0], ranked.Words, ranked.RarityBar, ranked.EveWeight, user, turnId, kusto, clock, cancellationToken, chunkVectors).ConfigureAwait(false);
            }, cancellationToken);
            var (instructions, instructionError) = await instructionsTask.ConfigureAwait(false);

            try
            {
                await pack.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A failed pack waits for the vector below, so an embedding failure is still reported first.
            }

            // Recall reads chunks by the prompt's vector, so a pack that succeeds waits for it up to a limit; one later still finishes on its own and is
            // cached for embed_turn. decision-pack-prompt-waits-on-the-prompt-vector-to-a-limit
            if (pack.IsCompletedSuccessfully && !embedTask.IsCompleted)
                await Task.WhenAny(embedTask, Task.Delay(promptVectorLimit, cancellationToken)).ConfigureAwait(false);
            List<double> embedding;
            if (pack.IsCompletedSuccessfully && !embedTask.IsCompleted)
            {
                _ = embedTask.ContinueWith(late => _ = late.Exception, TaskScheduler.Default);
                embedding = [];
            }
            else
                embedding = (await embedTask.ConfigureAwait(false))[0];
            var (read, packQuery) = await pack.ConfigureAwait(false);
            // A vector past the limit packs no memories, and the step says so rather than holding the answer longer.
            var (chunkCandidates, promptTurns, chunksError) = embedding.Count > 0 ? await chunksTask.ConfigureAwait(false)
                : ((IReadOnlyList<maas.Data.ChunkCandidate>)[], (IReadOnlyDictionary<string, double>)new Dictionary<string, double>(StringComparer.Ordinal),
                    (string?)$"the prompt's vector took longer than {promptVectorLimit.TotalSeconds:0.##} s");
            chunkCandidates = maas.Data.ReplacedTurns.Standing(chunkCandidates, read.Replaced);

            long started = clock.Start(StepEnrich);
            // One list of transcripts and chunks, each by its best of the three comparisons, the best Cap of it packed.
            var (packed, cut, chunks, listLeadIns, notPacked) = PackList(read, chunkCandidates, promptTurns);
            var nouns = read.Nouns;
            var similarCandidates = read.SimilarCandidates;
            var similar = similarCandidates.Take(MaxSimilarTurns).Select(turn => (JsonObject)turn.DeepClone()).ToList();
            double threshold = read.Threshold;
            int cap = maas.Data.RecallList.Places(read.PromptChunks, read.Cap);
            double eveWeight = read.EveWeight;
            string lookupQuery = packQuery;
            // The prompt's metadata, Analyze's when-lines, is not packed: the turns carry their own times. decision-enrich-prompt-is-the-one-enrichment
            // The person's own name on their side of each memory, read from their turns, since a chat sends no name with the prompt.
            // A recorded name can carry the sign-in after it, "Alex Doe (alex@example.com)"; the name alone is what a memory needs.
            string? personName = read.Said.Values.Select(turn => maas.Data.PackedMemories.NameOnly(turn.UserName)).FirstOrDefault(name => name.Length > 0);
            string enriched = PackPrompt(original, packed, null, timeZone, instructions, speakers, chunks, personName, promptChunks);
            clock.Mark(StepEnrich, started, new JsonObject
            {
                ["packedPrompt"] = enriched,
                ["packedTurnCap"] = cap,
                ["eveWeight"] = eveWeight,
                ["packedCount"] = packed.Count,
                ["chunkCount"] = chunks.Count,
                ["promptChunkCount"] = promptChunks.Count,
                ["chunksError"] = chunksError,
                ["cutCount"] = cut.Count,
                ["instructionCount"] = instructions.Count,
                ["instructionError"] = instructionError,
                ["precedingCount"] = listLeadIns,
                ["precedingError"] = null,
            });

            // Nearly always done by now; waited for because a worker may stop once the call has answered.
            foreach (var (step, append) in keeping)
                clock.Kept(step, await append.ConfigureAwait(false));

            return new JsonObject
            {
                ["ok"] = true,
                ["prompt"] = original,
                ["promptEmbedding"] = new JsonArray(embedding.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray()),
                ["lookup"] = new JsonObject
                {
                    ["terms"] = new JsonArray(nouns.Select(noun => (JsonNode?)JsonValue.Create(noun)).ToArray()),
                    ["places"] = new JsonArray(read.Places.Select(place => (JsonNode?)new JsonObject { ["name"] = place.Name, ["location"] = place.Location }).ToArray()),
                    ["query"] = lookupQuery,
                },
                ["nounEmbeddings"] = new JsonArray(read.NounEmbeddings.Select(noun => (JsonNode?)noun.DeepClone()).ToArray()),
                ["similarTurns"] = new JsonArray(similar.Select(turn => (JsonNode?)turn.DeepClone()).ToArray()),
                ["similarCandidates"] = new JsonArray(similarCandidates.Select(turn => (JsonNode?)turn.DeepClone()).ToArray()),
                ["similarityThreshold"] = threshold,
                ["packedTurnCap"] = cap,
                ["eveWeight"] = eveWeight,
                ["turnsBefore"] = read.TurnsBefore,
                ["packedTurns"] = new JsonArray(packed.Select(turn => (JsonNode?)turn).ToArray()),
                ["packedChunks"] = new JsonArray(chunks.Select(chunk => (JsonNode?)maas.Data.ChunkRecall.ToJson(chunk)).ToArray()),
                ["cutTurns"] = new JsonArray(cut.Select(turn => (JsonNode?)turn).ToArray()),
                ["notPacked"] = notPacked,
                ["enrichedPrompt"] = enriched,
                ["steps"] = clock.Steps(),
                ["totalMs"] = clock.Total(),
                ["instructionsStartMs"] = clock.Since(instructionsStarted),
                ["instructionsMs"] = EnrichClock.Between(instructionsStarted, instructionsEnded),
            };
        }
        catch (EnrichFailure failure)
        {
            failure.Steps ??= new JsonArray(clock.Steps().OfType<JsonObject>()
                .Where(step => step["ms"] is not null)
                .Select(step => (JsonNode?)step.DeepClone())
                .ToArray());
            throw;
        }
    }

    // EnrichCoreAsync with a failure as a value, because the invoke envelope buries a raised reason where a caller cannot branch on it.
    public static async Task<JsonObject> EnrichResultAsync(
        string? prompt,
        IReadOnlyList<JsonObject?>? findings,
        QueryRows? kusto,
        string? currentTurnId = "",
        string? timeZone = "",
        CancellationToken cancellationToken = default,
        string? userId = "",
        maas.Data.RecallOverrides? overrides = null,
        maas.Data.SpeakerNames? speakers = null,
        Func<JsonObject, CancellationToken, Task>? progress = null,
        EmbedTexts? embed = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send = null,
        TimeSpan? promptVectorLimit = null)
    {
        try
        {
            return await EnrichCoreAsync(prompt, findings, kusto, currentTurnId, timeZone, cancellationToken, userId, overrides, speakers, progress, embed, send, promptVectorLimit).ConfigureAwait(false);
        }
        catch (EnrichFailure failure)
        {
            var steps = failure.Steps ?? new JsonArray();
            return new JsonObject
            {
                ["ok"] = false,
                ["failure"] = failure.ToJson(),
                ["prompt"] = prompt ?? string.Empty,
                ["promptEmbedding"] = null,
                ["lookup"] = null,
                ["turns"] = new JsonArray(),
                ["similarTurns"] = new JsonArray(),
                ["similarityThreshold"] = null,
                ["packedTurnCap"] = null,
                ["eveWeight"] = null,
                ["turnsBefore"] = null,
                ["packedTurns"] = new JsonArray(),
                ["cutTurns"] = new JsonArray(),
                ["enrichedPrompt"] = prompt ?? string.Empty,
                ["steps"] = steps.DeepClone(),
                ["totalMs"] = steps.OfType<JsonObject>().Sum(step => JsonKinds.TryReadInteger(step["ms"], out long ms) ? ms : 0),
            };
        }
    }

    public static JsonObject Fingerprint() => new()
    {
        ["sha256"] = FingerprintSha256,
        ["steps"] = new JsonArray(Steps.Select(step => (JsonNode?)JsonValue.Create(step)).ToArray()),
    };

    // ---- the Logs lines ----

    private static string StepDetail(JsonObject step)
    {
        string name = JsonKinds.PythonText(step["name"]);

        if (name == StepEmbed)
            return $"{PythonValue(step["dimensions"])} dimensions";

        if (name == StepQuery)
        {
            var nouns = (step["terms"] as JsonArray ?? new JsonArray()).Select(noun => JsonKinds.PythonText(noun));
            return "prompt nouns [" + string.Join(", ", nouns) + "]; " + PythonValue(step["embedded"]) + " embedded";
        }

        if (name == StepSimilar)
        {
            var described = (step["turns"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(turn => $"{PythonValue(turn["turnId"])} similarity={PythonValue(turn["similarity"])}" +
                                (JsonKinds.IsTruthy(turn["packed"]) ? " packed" : string.Empty))
                .ToList();
            return $"threshold {PythonValue(step["threshold"])}; candidates: " + (described.Count > 0 ? string.Join("; ", described) : "none");
        }

        if (name == StepEnrich)
            return (step["packedTurnCap"] is null ? string.Empty
                    : $"packed {PythonValue(step["packedCount"])} of a cap of {PythonValue(step["packedTurnCap"])}, {PythonValue(step["cutCount"])} cut; ")
                + "packed prompt:\n" + JsonKinds.PythonText(step["packedPrompt"]);

        return string.Empty;
    }

    private static string PythonValue(JsonNode? node) => JsonKinds.PythonFormat(node);

    // One INFO line per step, which Logs does not keep, and a WARN for each noun left without a vector, since it matches nothing and the turn goes on.
    public static List<JsonObject> ToLogLines(JsonObject result)
    {
        var lines = new List<JsonObject>();
        foreach (var step in (result["steps"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
        {
            bool timed = JsonKinds.TryReadInteger(step["ms"], out long ms);
            lines.Add(new JsonObject
            {
                ["type"] = LogTypeEnrich,
                ["level"] = LevelInfo,
                ["message"] = $"Enrich {PythonValue(step["step"])}. {PythonValue(step["name"])} ({(timed ? ms + "ms" : "-")}): {StepDetail(step)}",
                ["durationMs"] = timed ? ms : 0,
            });
        }

        foreach (var word in (result["nounEmbeddings"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Where(word => word["embedding"] is not JsonArray { Count: > 0 }))
        {
            string reason = JsonKinds.PythonText(word["embeddingError"]).Trim();
            lines.Add(new JsonObject
            {
                ["type"] = LogTypeEnrich,
                ["level"] = LevelWarn,
                ["message"] = $"Enrich: \"{JsonKinds.PythonText(word["noun"])}\" has no vector, so it matched nothing: {(reason.Length > 0 ? reason : "embed_text gave no reason")}",
            });
        }

        return lines;
    }

    // One line for the whole call, its total and its three slowest steps, the way transcribe writes "Transcribed a turn in"; none when no step was timed.
    public static JsonObject? TimingLine(JsonObject result)
    {
        var timed = (result["steps"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Select(step => (Name: PythonValue(step["name"]), Ok: JsonKinds.TryReadInteger(step["ms"], out long ms), Ms: ms))
            .Where(step => step.Ok)
            .ToList();
        if (timed.Count == 0)
            return null;
        long total = JsonKinds.TryReadInteger(result["totalMs"], out long whole) ? whole : timed.Max(step => step.Ms);
        string slowest = string.Join(", ", timed.OrderByDescending(step => step.Ms).Take(3).Select(step => $"{step.Name} {step.Ms} ms"));
        return new JsonObject
        {
            ["type"] = LogTypeEnrich,
            ["level"] = LevelInfo,
            ["message"] = $"Enriched a prompt in {total} ms: {slowest}",
            ["durationMs"] = total,
        };
    }

    public static List<JsonObject> WrittenOnly(IEnumerable<JsonObject?>? lines)
        => (lines ?? Enumerable.Empty<JsonObject?>())
            .Where(line => JsonKinds.PythonText(line?["level"]).Trim().ToUpperInvariant() != LevelInfo)
            .Select(line => line ?? new JsonObject())
            .ToList();

    // Enrich's lines as Logs rows, sent through the Event Hub as the app's own narration is, typed by fnLogsFromEventHub.
    public static IReadOnlyList<maas.Data.LogCapture> BuildLogRecords(IReadOnlyList<JsonObject> lines, string? channel, string? turnId, DateTimeOffset at, IReadOnlyList<string> logIds)
        => lines.Select((line, index) => new maas.Data.LogCapture(
            index < logIds.Count ? logIds[index] : $"{turnId}-{index}",
            at,
            JsonKinds.FirstText(line["type"]) is { Length: > 0 } type ? type : LogTypeEnrich,
            string.Empty,
            string.Empty,
            JsonKinds.FirstText(line["level"]) is { Length: > 0 } level ? level : LevelInfo,
            string.Empty,
            string.Empty,
            JsonKinds.PythonText(line["message"]),
            JsonKinds.PythonText(line["reason"]),
            JsonKinds.TryReadPythonFloat(line["durationMs"], out double ms) ? (long)Math.Truncate(ms) : 0,
            channel ?? string.Empty,
            turnId ?? string.Empty,
            maas.Diagnostics.AppLog.CurrentSource)).ToList();
}

// A failed Enrich step with its user-visible reason.
public sealed class EnrichFailure : Exception
{
    public EnrichFailure(string step, string message, string? detail = null) : base($"{step}: {message}")
    {
        Step = step;
        FailureMessage = message;
        Detail = detail;
    }

    public string Step { get; }

    public string FailureMessage { get; }

    public string? Detail { get; }

    // The steps that had run when it failed, captured once both chains have finished.
    public JsonArray? Steps { get; set; }

    public JsonObject ToJson() => new()
    {
        ["step"] = Step,
        ["message"] = FailureMessage,
        ["detail"] = Detail,
    };
}

// Each step's own duration, since the vector and noun chains overlap; the total is wall time to the last step's end.
internal sealed class EnrichClock
{
    private readonly object _gate = new();
    private readonly long _began = Now();
    private long _ended;
    private readonly Dictionary<string, (long Ms, long StartMs, JsonObject Detail)> _marks = new(StringComparer.Ordinal);

    public EnrichClock() => _ended = _began;

    public static long Now() => Stopwatch.GetTimestamp();

    // When a moment fell on this clock, and how long lay between two moments, in milliseconds.
    public long Since(long ticks) => Milliseconds(ticks - _began);

    public static long Between(long started, long ended) => Milliseconds(ended - started);

    private static long Milliseconds(long ticks) => (long)(ticks * 1000.0 / Stopwatch.Frequency);

    private readonly Dictionary<string, long> _starts = new(StringComparer.Ordinal);

    // A step begun, so a snapshot can say it is running; returns the moment it began, for its Mark.
    public long Start(string step)
    {
        long now = Now();
        lock (_gate)
            _starts[step] = now;
        return now;
    }

    // Every step by name, waiting, running for how long, or done with its time, and how long Enrich has run.
    public JsonObject Snapshot()
    {
        long now = Now();
        lock (_gate)
        {
            var steps = new JsonArray();
            foreach (string name in EnrichPrompt.Steps)
            {
                var step = new JsonObject { ["name"] = name };
                if (_marks.TryGetValue(name, out var mark))
                {
                    step["state"] = "done";
                    step["startMs"] = mark.StartMs;
                    step["ms"] = mark.Ms;
                }
                else if (_starts.TryGetValue(name, out long started))
                {
                    step["state"] = "running";
                    step["startMs"] = Milliseconds(started - _began);
                    step["ms"] = Milliseconds(now - started);
                }
                else
                {
                    step["state"] = "waiting";
                }
                steps.Add(step);
            }
            return new JsonObject { ["status"] = true, ["elapsedMs"] = Milliseconds(now - _began), ["steps"] = steps };
        }
    }

    public void Mark(string step, long started, JsonObject detail)
    {
        long ended = Now();
        lock (_gate)
        {
            _marks[step] = (Milliseconds(ended - started), Milliseconds(started - _began), detail);
            _ended = Math.Max(_ended, ended);
        }
    }

    // A step's vectors written to the cache, or why not, beside what the step already said; the wait counts in Enrich's total.
    public void Kept(string step, string? error)
    {
        long now = Now();
        lock (_gate)
        {
            _ended = Math.Max(_ended, now);
            if (error is not null && _marks.TryGetValue(step, out var mark))
                mark.Detail["cacheError"] = JsonKinds.StringOrNull(mark.Detail["cacheError"]) is { } said ? said + "; " + error : error;
        }
    }

    public JsonArray Steps()
    {
        lock (_gate)
        {
            var steps = new JsonArray();
            for (int index = 0; index < EnrichPrompt.Steps.Count; index++)
            {
                string name = EnrichPrompt.Steps[index];
                bool marked = _marks.TryGetValue(name, out var mark);
                var step = new JsonObject
                {
                    ["step"] = index + 1,
                    ["name"] = name,
                    ["ms"] = marked ? (JsonNode?)mark.Ms : null,
                    ["startMs"] = marked ? (JsonNode?)mark.StartMs : null,
                };
                if (marked)
                {
                    foreach (var detail in mark.Detail)
                        step[detail.Key] = JsonKinds.Copy(detail.Value);
                }
                steps.Add(step);
            }
            return steps;
        }
    }

    public long Total()
    {
        lock (_gate)
            return Milliseconds(_ended - _began);
    }
}
