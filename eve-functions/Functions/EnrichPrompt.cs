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

// The Enrich stage: embed the prompt for its own turn, read recall's pieces from small Data Explorer functions, choose in C# with RecallList, and
// write the packed prompt with the instructions in force. decision-orchestration-lives-in-the-function-app
public static class EnrichPrompt
{
    // A declared label rather than the hash of any text; Deploy compares the running one against it.
    public const string FingerprintSha256 = "e8ef17ac1e6bc22832e9d2d79007bf0adda5ef39749d2368efbb917ad361b7f3";

    public const string StepEmbed = "embed prompt";
    public const string StepQuery = "parse and embed words";
    public const string StepEnrich = "pack prompt";
    // The reads enrich_prompt makes before choosing, each its own step so each says when it ran and how long it took.
    public const string StepParse = "parse prompt";
    public const string StepNameThings = "name things";
    public const string StepEmbedWords = "embed words";
    public const string StepMatchNodes = "match nodes";
    public const string StepQueryChunks = "query chunks";
    public const string StepSaid = "read turns";
    public const string StepSettings = "read settings";
    public const string StepInstructions = "read instructions";
    public static readonly IReadOnlyList<string> Steps = [StepEmbed, StepQuery, StepEnrich, StepParse, StepEmbedWords, StepSaid, StepSettings, StepInstructions, StepMatchNodes, StepQueryChunks, StepNameThings];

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

    // pack_prompt, private, no route and no tool. Each chunk the recall list packed, best score first, its score left to the report, then the instructions and
    // when-lines, then the prompt last. No turn is ever packed. decision-the-packed-prompt-packs-memories-in-list-order, decision-recall-goes-through-nodes-to-chunks
    public static string PackPrompt(
        string prompt, IEnumerable<JsonObject?>? findings = null, string? timeZone = "", IEnumerable<string>? instructions = null,
        IReadOnlyList<maas.Data.RecalledChunk>? chunks = null, IReadOnlyList<string>? promptChunks = null)
    {
        var blocks = new List<string>();
        var heads = InstructionParts(instructions).Concat(WhenLines(findings)).ToList();

        // Each memory's place, kind and stamp lead its line, "#1, Preference (202612061706): …", the fewest tokens that still say what and when.
        var ranked = (chunks ?? []).OrderBy(chunk => chunk.PromptChunk).ThenByDescending(chunk => chunk.Similarity)
            .Select((chunk, place) => (chunk.PromptChunk, Block: maas.Data.PackedMemories.HeadingOf(place + 1, chunk.Kind) + " " + maas.Data.PackedMemories.Chunk(
                chunk.Said is { } at ? FormatRecalledDatetime(at.ToString("o", CultureInfo.InvariantCulture), timeZone) : "undated", chunk.Chunk))).ToList();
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
            if (ranked.Count > 0)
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
        => PackPrompt(prompt, instructions: instructions);

    // get_instructions, private, no route and no tool: the instructions in force, in the order packed; a failed read packs none and says why.
    // decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    // Everyone's and the asking person's own; with no person named, everyone's alone.
    public static Task<(IReadOnlyList<string> Texts, string? Error)> GetInstructionsAsync(QueryRows kusto, string userId, CancellationToken cancellationToken)
        => ReadColumnOrReasonAsync(kusto, maas.Data.InstructionTable.ForQuery(userId), "Text", cancellationToken);

    // parse_nouns, private, no route and no tool: a text's nouns, each once, in the order said; a failed read finds none and says why.
    // decision-a-function-is-one-name-in-data-explorer-and-the-function-app
    public static async Task<(IReadOnlyList<string> Nouns, string? Error)> ParseNounsAsync(QueryRows kusto, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
            return ([], null);
        var (nouns, error) = await ReadColumnOrReasonAsync(kusto, maas.Data.RecallQueries.ParseNouns(text), "Noun", cancellationToken).ConfigureAwait(false);
        return (nouns.Distinct(StringComparer.Ordinal).ToArray(), error);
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

    // query_chunks, private, no route and no tool: each memory by its cosine with each Prompt Chunk, or, through nodes, those they lead to and the
    // path there; none, and why, when the read fails. decision-memories-are-matched-by-cosine-similarity-alone
    private static async Task<(IReadOnlyList<maas.Data.ChunkCandidate> Chunks, IReadOnlyList<maas.Data.ScoreSpread> Spreads, maas.Data.RecallPath? Path, string? Error)> QueryChunksAsync(
        IReadOnlyList<IReadOnlyList<double>> promptVectors, string userId, string currentTurnId, QueryRows kusto, EnrichClock clock, CancellationToken cancellationToken,
        IReadOnlyList<maas.Data.RecallRule>? rules = null, maas.Data.NodeRecall.Asked? through = null)
    {
        // The nodes' read is timed apart from the memories', so the slow one of the two is found.
        string reading = through is null ? StepQueryChunks : StepMatchNodes;
        long started = clock.Start(reading);
        try
        {
            var matches = through is null ? null : new maas.Data.NodeRecall.Matches(through, await kusto(maas.Data.NodeRecall.MatchedQuery(through, userId), cancellationToken).ConfigureAwait(false));
            if (matches is not null)
            {
                clock.Mark(reading, started, new JsonObject { ["nodes"] = matches.Nodes.Count });
                started = clock.Start(reading = StepQueryChunks);
            }
            // Words close to no node lead to no memory, so none is read for.
            var rows = matches is { Nodes.Count: 0 } ? [] : await kusto(maas.Data.ChunkRecall.Pile(promptVectors, userId, currentTurnId, rules, matches), cancellationToken).ConfigureAwait(false);
            var (chunks, spreads, path) = matches is null ? (maas.Data.ChunkRecall.ReadPile(rows), maas.Data.ChunkRecall.ReadSpreads(rows), null)
                : maas.Data.NodeRecall.ReadPulled(matches, rows, promptVectors.Count, (rules ?? maas.Data.RecallRules.All).Contains(maas.Data.RecallRules.ClosestRead));
            clock.Mark(StepQueryChunks, started, new JsonObject { ["chunks"] = chunks.Count });
            return (chunks, spreads, path, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The cluster's own words are the reason; "answered 400" alone says nothing a round can act on.
            // Every read's failure is made under the words' step, so this one is named for the read it was.
            string reason = exception is EnrichFailure failure
                ? $"{reading}: {failure.FailureMessage} {JsonKinds.Truncate(failure.Detail ?? string.Empty, 300)}".TrimEnd()
                : ExceptionText.Of(exception);
            clock.Mark(reading, started, new JsonObject { ["chunks"] = 0, ["error"] = reason });
            return ([], [], null, reason);
        }
    }

    // The recall list packed, the best Cap for each Prompt Chunk, and the few that just missed.
    public static (List<maas.Data.RecalledChunk> Chunks, JsonArray NotPacked) PackList(PackRead read, IReadOnlyList<maas.Data.ChunkCandidate> chunkCandidates, IReadOnlyList<maas.Data.ScoreSpread> spreads, IReadOnlyList<maas.Data.RecallRule>? rules = null)
    {
        var packed = maas.Data.RecallList.Pack(chunkCandidates, spreads, read.PromptChunks.Count, read.Threshold, read.Cap, rules);

        // The next few after what was packed, each with its score and why it was left out, so a reader sees what just missed and by how much.
        var chunkText = chunkCandidates.GroupBy(chunk => (chunk.TurnId, chunk.Position)).ToDictionary(group => group.Key, group => group.First());
        var notPacked = new JsonArray(packed.Entries.Where(item => !item.Packed).Take(MostNotPackedShown).Select(item =>
        {
            var chunk = chunkText.GetValueOrDefault((item.Entry.TurnId, item.Entry.Position));
            return (JsonNode?)new JsonObject
            {
                ["kind"] = "chunk",
                ["said"] = chunk?.Said?.ToString("o", CultureInfo.InvariantCulture) ?? string.Empty,
                ["text"] = maas.Data.PackedMemories.OneLine(chunk?.Chunk),
                ["score"] = item.Entry.Score,
                ["promptScore"] = item.Entry.Score,
                ["equation"] = item.Entry.Equation,
                ["why"] = item.Why,
                ["tier"] = maas.Data.ChunkRecall.TierName(item.Entry.Position),
            };
        }).ToArray());
        return (packed.Chunks.ToList(), notPacked);
    }

    // How many of the memories that just missed are kept with a Packed Prompt, never sent to the model: enough to see where a list stopped short.
    public const int MostNotPackedShown = 10;

    // Line breaks and runs of space inside an instruction or a speaker's name become one space, so each stays on its line.
    public static string OneLine(string? text)
        => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // One query against Data Explorer, returning the PrimaryResult rows or throwing.
    public delegate Task<IReadOnlyList<JsonObject>> QueryRows(string query, CancellationToken cancellationToken);

    // The prompt's vector through the same cache enrich_prompt uses, check_cache, embed_text on a miss, then append_cache, so the desktop and
    // Claude embed a prompt once between them; a cache that fails is noted and the turn goes on. decision-one-embedding-cache-for-every-text
    // Each Prompt Chunk's vector is made in the same call, the whole prompt's first; a chunk that got none is empty and matches nothing.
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
    internal static async Task<(List<(string Noun, string Kind, string Location)> Terms, string Corrected)> ParsePromptAsync(
        string original, string userId, QueryRows kusto, EnrichClock clock, CancellationToken cancellationToken)
    {
        long started = clock.Start(StepParse);
        // The parse reads the prompt with its spelling corrected; the Transcript keeps it as typed.
        var (corrected, fixes, correctError, own) = await CorrectPrompt.CorrectAsync(original, kusto, cancellationToken, userId).ConfigureAwait(false);
        var nounsRead = ParseNounsAsync(kusto, corrected, cancellationToken);
        var placesRead = ParseLocationsAsync(kusto, corrected, cancellationToken);
        var (places, placeError) = await placesRead.ConfigureAwait(false);
        var (nouns, nounError) = await nounsRead.ConfigureAwait(false);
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
        return (terms, corrected);
    }

    // parse_nouns' nouns and the prompt's places as one list, a word both find kept as both.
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

    // What recall read before the chunks: the prompt's nouns, each with the vector embed_text gave it, and the settings the chunks are chosen by.
    public sealed record PackRead(List<string> Nouns, List<JsonObject> NounEmbeddings, double Threshold, int Cap)
    {
        // The prompt's words parse_locations found as places, each with the place GeoNames matched, so the record says them apart from the nouns.
        public IReadOnlyList<(string Name, string Location)> Places { get; init; } = [];

        // The prompt's words with their vectors, which nodes will be found by; no word scores a memory. decision-memories-are-matched-by-cosine-similarity-alone
        public IReadOnlyList<maas.Data.PromptWord> Words { get; init; } = [];
        // The turns whose answer was taken back, so no chunk that stands on them alone is packed.
        public IReadOnlySet<string> Replaced { get; init; } = new HashSet<string>(StringComparer.Ordinal);

        // The prompt's chunks, each recalled for on its own.
        public IReadOnlyList<string> PromptChunks { get; init; } = [];

        // The prompt once its spelling is corrected, as the parse read it.
        public string Corrected { get; init; } = string.Empty;

        // The prompt's words to match nodes by, when recall goes through them; null when it scores every memory.
        public maas.Data.NodeRecall.Asked? Through { get; init; }

        // Whose names the Bronze nodes go by.
        public maas.Data.BronzeRows Bronze { get; init; } = maas.Data.BronzeRows.Dictionaries;
    }

    // Recall in steps, each a small read of its own: the settings, the answers taken back and the prompt's words and places at once, then the words embedded.
    // decision-orchestration-lives-in-the-function-app
    private static async Task<PackRead> PackAsync(
        string original, string currentTurnId, string userId, QueryRows kusto, EmbedTexts embed, EnrichClock clock, CancellationToken cancellationToken, maas.Data.RecallOverrides? overrides,
        Action<string, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)>>? keep = null, TaskCompletionSource<bool>? throughNodes = null, NameThings.Asker? nameThings = null)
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
        // Answers taken back are no rule of recall through nodes, so there no turn is read for them; a try sets both roads side by side and reads them for the other.
        // decision-recall-goes-through-nodes-to-chunks
        async Task<IReadOnlyList<JsonObject>> SaidAgainAsync()
            => throughNodes is not null && Number((await settingsRead.ConfigureAwait(false)).FirstOrDefault() ?? new JsonObject(), "ThroughNodes") >= 1 ? []
                : await Read(StepSaid, maas.Data.RecallQueries.SaidAgain(userId, currentTurnId), "Reading the prompts said twice", rows => new JsonObject { ["turns"] = rows.Count }).ConfigureAwait(false);
        var saidRead = SaidAgainAsync();
        // Said as soon as it is read, since the chunks wait on it alone when recall scores every memory.
        if (throughNodes is not null)
            _ = settingsRead.ContinueWith(read => throughNodes.TrySetResult(read.IsCompletedSuccessfully && Number(read.Result.FirstOrDefault() ?? new JsonObject(), "ThroughNodes") >= 1), TaskScheduler.Default);
        long wordsStarted = clock.Start(StepQuery);
        // Asked as the spelling is corrected and the words are parsed, so it adds only what it takes past them.
        var naming = NamedAsync(original, currentTurnId, nameThings, clock, cancellationToken);
        var (parsed, corrected) = await ParsePromptAsync(original, userId, kusto, clock, cancellationToken).ConfigureAwait(false);
        var terms = await naming.ConfigureAwait(false) is { Why.Length: 0 } things ? InPlaceOf(parsed, things.Names) : parsed;
        var wordsRead = terms.Count == 0 ? Task.FromResult<IReadOnlyList<maas.Data.PromptWord>>([])
            : EmbedWordsAsync(terms.Select(term => (term.Noun, term.Kind)).ToList(), kusto, embed, keep, clock, cancellationToken);

        var settingsRow = (await settingsRead.ConfigureAwait(false)).FirstOrDefault() ?? new JsonObject();
        var words = (await wordsRead.ConfigureAwait(false)).ToList();
        // The prompt's words as the client reads them, from parsing to the last vector, named as the step that once did both.
        clock.Mark(StepQuery, wordsStarted, new JsonObject
        {
            ["terms"] = new JsonArray(terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).Select(noun => (JsonNode?)noun).ToArray()),
            ["embedded"] = words.Count(word => word.Embedding is JsonArray { Count: > 0 }),
        });
        // decision-an-answer-taken-back-is-left-out-when-memory-is-read
        var replaced = maas.Data.ReplacedTurns.Among((await saidRead.ConfigureAwait(false)).Select(row => (Text(row, "TurnId"),
            DateTimeOffset.TryParse(Text(row, "Timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null,
            JsonKinds.PythonText(row["Prompt"]), JsonKinds.PythonText(row["Response"]))));
        bool through = Number(settingsRow, "ThroughNodes") >= 1;
        // The person's name is read only while the prompt's names are, where a memory is found by a thing's own words and never by theirs.
        var bronze = Number(settingsRow, "ByPrompt") is not >= 1 ? maas.Data.BronzeRows.Dictionaries
            : new(true, userId, await PersonNameAsync(userId, kusto, cancellationToken).ConfigureAwait(false));
        var children = maas.Data.RecallRules.Parts(original, through ? maas.Data.NodeRecall.PageRules : null);
        return new PackRead(
            terms.Select(term => term.Noun).Distinct(StringComparer.Ordinal).ToList(),
            words.OrderBy(word => word.Noun, StringComparer.Ordinal)
                .Select(word => new JsonObject { ["noun"] = word.Noun, ["embedding"] = word.Embedding?.DeepClone(), ["embeddingError"] = word.EmbeddingError }).ToList(),
            Number(settingsRow, "Bar") ?? maas.Data.RecallSimilarity.Default,
            Math.Max(1, (int)Math.Round(Number(settingsRow, "Cap") ?? maas.Data.RecallPackedTurns.Default, MidpointRounding.ToEven)))
        {
            Places = terms.Where(term => term.Location.Length > 0).Select(term => (term.Noun, term.Location)).ToList(),
            Words = words,
            PromptChunks = children,
            Corrected = corrected,
            Through = through ? Asked(words, Number(settingsRow, "NodeScore") ?? maas.Data.RecallRankSetting.NodeScore.Default, children, corrected, bronze) : null,
            Bronze = bronze,
            Replaced = replaced,
        };
    }

    // The things the Tin Node prompt named, or null while none is in use.
    private static async Task<NameThings.Named?> NamedAsync(string original, string turnId, NameThings.Asker? nameThings, EnrichClock clock, CancellationToken cancellationToken)
    {
        long started = EnrichClock.Now();
        if (nameThings is null || await nameThings(original, turnId, cancellationToken).ConfigureAwait(false) is not { } named)
            return null;
        clock.Mark(StepNameThings, started, new JsonObject { ["things"] = new JsonArray(named.Names.Select(name => (JsonNode?)name).ToArray()), [NameThings.WhyKey] = named.Why.Length == 0 ? null : named.Why });
        return named;
    }

    // The names in place of the dictionaries' words, one that is a place they know still said to be it.
    private static List<(string Noun, string Kind, string Location)> InPlaceOf(IReadOnlyList<(string Noun, string Kind, string Location)> parsed, IReadOnlyList<string> names)
        => names.Select(name => name.ToLowerInvariant()).Distinct(StringComparer.Ordinal)
            .Select(name => parsed.FirstOrDefault(term => term.Noun == name && term.Location.Length > 0) is { Noun: not null } place ? place : (name, maas.Data.TranscriptEntities.NounKind, string.Empty)).ToList();

    // Without it a thing named for the person is found by their name as well, which is worth no failed turn.
    private static async Task<string> PersonNameAsync(string userId, QueryRows kusto, CancellationToken cancellationToken)
    {
        try { return (await kusto(maas.Data.TurnSummary.PersonNameQuery(userId), cancellationToken).ConfigureAwait(false)).Select(row => JsonKinds.PythonText(row["Name"]).Trim()).FirstOrDefault() ?? string.Empty; }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken)) { return string.Empty; }
    }

    // Each child's own words are found in it as it reads once its spelling is corrected, wherever the correction splits the same way.
    private static maas.Data.NodeRecall.Asked Asked(IReadOnlyList<maas.Data.PromptWord> words, double bar, IReadOnlyList<string> children, string corrected, maas.Data.BronzeRows bronze)
        => (maas.Data.NodeRecall.Asked.Of(words, bar) with { Rows = bronze }).Split(maas.Data.RecallRules.Parts(corrected, maas.Data.NodeRecall.PageRules) is { } mended && mended.Count == children.Count ? mended : children);

    // try_recall: one prompt recalled as today and through nodes, side by side, writing nothing. The road through nodes goes by the page's rules alone. decision-recall-uses-only-what-the-recall-rule-set-shows
    public static async Task<JsonObject> TryRecallAsync(string prompt, string userId, double? nodeScore, QueryRows kusto, EmbedTexts embed, CancellationToken cancellationToken, bool timed = false, NameThings.Asker? nameThings = null)
    {
        var clock = new EnrichClock();
        var readTask = PackAsync(prompt, string.Empty, userId, kusto, embed, clock, cancellationToken, null, nameThings: nameThings);
        var parts = maas.Data.RecallRules.Parts(prompt);
        var vectors = await EmbedAsync(prompt, parts, kusto, embed, null, clock, cancellationToken).ConfigureAwait(false);
        var read = await readTask.ConfigureAwait(false);
        var asked = Asked(read.Words, nodeScore ?? read.Threshold, parts, read.Corrected, read.Bronze);

        async Task<JsonObject> Road(IReadOnlyList<List<double>> given, IReadOnlyList<maas.Data.RecallRule> rules, maas.Data.NodeRecall.Asked? through)
        {
            long began = EnrichClock.Now();
            // Nothing leads to a memory when the prompt names nothing, and the try says so plainly.
            if (through is { Words.Count: 0 })
                return new JsonObject { ["packed"] = new JsonArray(), ["notPacked"] = new JsonArray(), ["memories"] = 0, ["why"] = maas.Data.NodeRecall.NamesNothing };
            var (found, spreads, _, error) = await QueryChunksAsync(given, userId, string.Empty, kusto, new EnrichClock(), cancellationToken, rules, through).ConfigureAwait(false);
            var (chunks, notPacked) = PackList(read with { PromptChunks = maas.Data.RecallRules.Parts(prompt, rules) }, maas.Data.RecallRules.Standing(found, read.Replaced, rules), spreads, rules);
            return new JsonObject
            {
                ["packed"] = new JsonArray(chunks.Select(chunk => (JsonNode?)maas.Data.ChunkRecall.ToJson(chunk)).ToArray()),
                ["notPacked"] = notPacked,
                ["memories"] = spreads.FirstOrDefault()?.Count ?? 0,
                ["lines"] = new JsonArray(spreads.Select(spread => (JsonNode?)JsonValue.Create(maas.Data.RecallList.Line(spread, rules))).ToArray()),
                ["why"] = error ?? string.Empty,
                ["milliseconds"] = EnrichClock.Between(began, EnrichClock.Now()),
            };
        }

        var each = vectors.Count > 1 ? vectors.Skip(1).ToList() : vectors;
        var today = Road(each, maas.Data.RecallRules.All, null);
        var through = Road(each, maas.Data.NodeRecall.PageRules, asked);
        var nodes = asked.Words.Count == 0 ? [] : await kusto(maas.Data.NodeRecall.NearestQuery(asked, userId), cancellationToken).ConfigureAwait(false);
        var answer = new JsonObject
        {
            ["prompt"] = prompt,
            ["words"] = maas.Data.NodeRecall.Shown(asked, nodes),
            ["nodeScore"] = asked.Bar,
            ["throughNodes"] = await through.ConfigureAwait(false),
            ["today"] = await today.ConfigureAwait(false),
        };
        // Only once both roads are done, since two queries at once slow each other.
        if (timed && asked.Words.Count > 0)
            answer[maas.Data.NodeRecall.TimedField] = await TimedAsync(each, userId, asked, kusto, cancellationToken).ConfigureAwait(false);
        return answer;
    }

    // How long the search takes up to and including each part, one after another: the read of the nodes, then the memories they lead to, then both reads whole.
    private static async Task<JsonArray> TimedAsync(IReadOnlyList<IReadOnlyList<double>> vectors, string userId, maas.Data.NodeRecall.Asked asked, QueryRows kusto, CancellationToken cancellationToken)
    {
        var times = new JsonArray();
        async Task<IReadOnlyList<JsonObject>> Time(string step, params string[] queries)
        {
            long began = EnrichClock.Now();
            IReadOnlyList<JsonObject> rows = [];
            foreach (string query in queries)
                rows = await kusto(query, cancellationToken).ConfigureAwait(false);
            times.Add((JsonNode?)new JsonObject { ["step"] = step, ["milliseconds"] = EnrichClock.Between(began, EnrichClock.Now()) });
            return rows;
        }

        string nodes = maas.Data.NodeRecall.MatchedQuery(asked, userId);
        foreach (var (step, upTo) in maas.Data.NodeRecall.Steps(nodes))
            await Time(step, upTo).ConfigureAwait(false);
        var matches = new maas.Data.NodeRecall.Matches(asked, await Time("Nodes", nodes).ConfigureAwait(false));
        if (matches.Nodes.Count == 0)
        {
            await Time("Whole", nodes).ConfigureAwait(false);
            return times;
        }
        string pile = maas.Data.ChunkRecall.Pile(vectors, userId, string.Empty, maas.Data.NodeRecall.PageRules, matches);
        foreach (var (step, upTo) in maas.Data.NodeRecall.Steps(pile))
            await Time(step, upTo).ConfigureAwait(false);
        await Time("Memories", pile).ConfigureAwait(false);
        await Time("Whole", nodes, pile).ConfigureAwait(false);
        return times;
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
        Func<JsonObject, CancellationToken, Task>? progress = null,
        EmbedTexts? embed = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send = null,
        TimeSpan? promptVectorLimit = null,
        NameThings.Asker? nameThings = null)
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
            return await EnrichStepsAsync(original, findings, kusto, embed, timeZone, cancellationToken, user, turnId, overrides, clock, send, promptVectorLimit ?? PromptVectorLimit, nameThings).ConfigureAwait(false);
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
        maas.Data.RecallOverrides? overrides, EnrichClock clock, Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send,
        TimeSpan promptVectorLimit, NameThings.Asker? nameThings)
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
            var promptChunks = maas.Data.RecallRules.Parts(original);
            // New vectors are kept beside recall, never before it, since on a new worker opening Event Hub held the search up.
            // decision-a-first-question-waits-for-no-sign-in-and-no-cache-write
            var keeping = new System.Collections.Concurrent.ConcurrentQueue<(string Step, Task<string?> Append)>();
            Action<string, IReadOnlyList<(string Text, IReadOnlyList<double> Vector)>>? keep = send is null ? null
                : (step, made) => keeping.Enqueue((step, AppendCacheAsync(send, made, DateTimeOffset.UtcNow, cancellationToken)));
            var embedTask = Task.Run(() => EmbedAsync(original, promptChunks, kusto, embed, keep, clock, cancellationToken), cancellationToken);
            var throughNodes = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pack = Task.Run(() => PackAsync(original, turnId, user, kusto, embed, clock, cancellationToken, overrides, keep, throughNodes, nameThings), cancellationToken);
            // However the pack ends, the chunks stop waiting, and a pack that read its settings says the same as they did.
            _ = pack.ContinueWith(done => throughNodes.TrySetResult(done.IsCompletedSuccessfully && done.Result.Through is not null), TaskScheduler.Default);
            // query_chunks needs the prompt's vectors and which way recall goes, so it starts as they land, and through nodes the words' vectors too; a read that
            // fails packs no chunks and says why.
            var chunksTask = Task.Run(async () =>
            {
                IReadOnlyList<List<double>> vectors;
                try
                {
                    vectors = await embedTask.ConfigureAwait(false);
                    if (await throughNodes.Task.ConfigureAwait(false) && (await pack.ConfigureAwait(false)).Through is { } asked)
                        return asked.Words.Count == 0 ? ([], [], new maas.Data.RecallPath([], []), null)
                            : await QueryChunksAsync(vectors.Count > 1 ? vectors.Skip(1).ToList() : vectors, user, turnId, kusto, clock, cancellationToken, maas.Data.NodeRecall.PageRules, asked).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    return ((IReadOnlyList<maas.Data.ChunkCandidate>)[], (IReadOnlyList<maas.Data.ScoreSpread>)[], (maas.Data.RecallPath?)null, (string?)ExceptionText.Of(exception));
                }
                return await QueryChunksAsync(vectors.Count > 1 ? vectors.Skip(1).ToList() : vectors, user, turnId, kusto, clock, cancellationToken).ConfigureAwait(false);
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
            var read = await pack.ConfigureAwait(false);
            // A vector past the limit packs no memories, and the step says so rather than holding the answer longer.
            var (chunkCandidates, spreads, recallPath, chunksError) = embedding.Count > 0 ? await chunksTask.ConfigureAwait(false)
                : ([], [], null, (string?)$"the prompt's vector took longer than {promptVectorLimit.TotalSeconds:0.##} s");
            var rules = read.Through is null ? null : maas.Data.NodeRecall.PageRules;
            chunkCandidates = maas.Data.RecallRules.Standing(chunkCandidates, read.Replaced, rules);

            long started = clock.Start(StepEnrich);
            var (chunks, notPacked) = PackList(read, chunkCandidates, spreads, rules);
            var nouns = read.Nouns;
            double threshold = read.Threshold;
            int cap = read.Cap;
            // The prompt's metadata, Analyze's when-lines, is not packed: the chunks carry their own times. decision-enrich-prompt-is-the-one-enrichment
            string enriched = PackPrompt(original, null, timeZone, instructions, chunks, read.PromptChunks);
            clock.Mark(StepEnrich, started, new JsonObject
            {
                ["packedPrompt"] = enriched,
                ["packedTurnCap"] = cap,
                ["chunkCount"] = chunks.Count,
                ["promptChunkCount"] = read.PromptChunks.Count,
                ["chunksError"] = chunksError,
                [maas.Data.RecallPath.Key] = recallPath?.With(chunks).Line(),
                ["instructionCount"] = instructions.Count,
                ["instructionError"] = instructionError,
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
                },
                ["nounEmbeddings"] = new JsonArray(read.NounEmbeddings.Select(noun => (JsonNode?)noun.DeepClone()).ToArray()),
                ["similarityThreshold"] = threshold,
                ["packedTurnCap"] = cap,
                ["packedChunks"] = new JsonArray(chunks.Select(chunk => (JsonNode?)maas.Data.ChunkRecall.ToJson(chunk)).ToArray()),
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
        Func<JsonObject, CancellationToken, Task>? progress = null,
        EmbedTexts? embed = null,
        Func<IReadOnlyList<byte[]>, CancellationToken, Task>? send = null,
        TimeSpan? promptVectorLimit = null,
        NameThings.Asker? nameThings = null)
    {
        try
        {
            return await EnrichCoreAsync(prompt, findings, kusto, currentTurnId, timeZone, cancellationToken, userId, overrides, progress, embed, send, promptVectorLimit, nameThings).ConfigureAwait(false);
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
                ["similarityThreshold"] = null,
                ["packedTurnCap"] = null,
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

        if (name == StepEnrich)
            return (step["packedTurnCap"] is null ? string.Empty
                    : $"packed {PythonValue(step["chunkCount"])} of a cap of {PythonValue(step["packedTurnCap"])}; ")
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
