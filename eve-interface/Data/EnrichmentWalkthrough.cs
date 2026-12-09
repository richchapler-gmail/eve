using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using maas.Providers;

namespace maas.Data;

// What the Enrichment page shows for one live Enrich call, step by step, each number as the sum or product Enrich worked it out from.
// Built only from what Enrich returned, so the page shows what the stage did rather than a second calculation of it.
public static class EnrichmentWalkthrough
{
    public sealed record Step(string Title, string Body);

    public static IReadOnlyList<Step> Steps(Enrichment enrichment)
    {
        ArgumentNullException.ThrowIfNull(enrichment);
        double eveWeight = enrichment.EveWeight ?? RecallEveWeight.Default;

        return
        [
            new("The prompt's nouns, what the graph is searched for", enrichment.Terms.Count == 0
                ? "fnParse found no nouns, so noun recall looked nothing up."
                : string.Join(", ", enrichment.Terms)),
            new("Why each turn was packed or not, in the order it was packed", WhyPacked(enrichment, eveWeight)),
            new("The packed prompt, as MaaS was given it", enrichment.EnrichedPrompt),
        ];
    }

    // One block per past turn Enrich looked at: the graph items that matched it, the turn, both vector scores, the calculation, and why it was
    // packed, cut or left; packed turns first in the order they were packed, then the cut, then the rest by noun score and then meaning.
    public static string WhyPacked(Enrichment enrichment, double eveWeight)
    {
        var culture = CultureInfo.InvariantCulture;
        string Number(double value) => value.ToString("0.###", culture);

        var nouns = enrichment.NounCandidates.Select((turn, index) => (turn, index)).ToDictionary(pair => pair.turn.TurnId, StringComparer.Ordinal);
        var meanings = (enrichment.SimilarCandidates.Count > 0 ? enrichment.SimilarCandidates : enrichment.SimilarTurns)
            .Select((turn, index) => (turn, index)).ToDictionary(pair => pair.turn.TurnId, StringComparer.Ordinal);
        var packed = enrichment.PackedTurns.Select((turn, index) => (turn, index)).ToDictionary(pair => pair.turn.TurnId, StringComparer.Ordinal);
        var cut = enrichment.CutTurns.Select(turn => turn.TurnId).ToHashSet(StringComparer.Ordinal);
        string threshold = enrichment.SimilarityThreshold is { } read ? Number(read) : "the threshold";
        int cap = enrichment.PackedTurnCap ?? RecallPackedTurns.Default;

        var ids = nouns.Keys.Concat(meanings.Keys).Distinct(StringComparer.Ordinal)
            .OrderBy(id => packed.TryGetValue(id, out var at) ? at.index : int.MaxValue)
            .ThenBy(id => cut.Contains(id) ? 0 : 1)
            .ThenByDescending(id => nouns.TryGetValue(id, out var noun) ? noun.turn.WeightedScore : -1)
            .ThenByDescending(id => meanings.TryGetValue(id, out var meaning) ? meaning.turn.Similarity : -1)
            .ToArray();
        if (ids.Length == 0)
            return "No past turn shared a noun with the prompt or was ranked by meaning, so nothing was packed.";

        var lines = new List<string>
        {
            $"Noun score = (nouns you said) × 1 + (nouns only MaaS said) × {Number(eveWeight)}; the 3 highest are picked.",
            $"Meaning = the larger of cosine(prompt, what you said) and cosine(prompt, what MaaS said) × {Number(eveWeight)}; the 5 closest that reach {threshold} are picked.",
            $"Packed = the noun picks in order, then the meaning picks, at most {cap}; the rest are cut.",
        };

        foreach (string id in ids)
        {
            nouns.TryGetValue(id, out var noun);
            meanings.TryGetValue(id, out var meaning);
            string when = noun.turn?.DateTime ?? meaning.turn?.DateTime ?? string.Empty;
            string verdict = packed.TryGetValue(id, out var at) ? $"packed {Ordinal(at.index + 1)}" : cut.Contains(id) ? $"cut, past the cap of {cap}" : "not packed";
            lines.Add("");
            lines.Add($"{when} · {verdict}");

            if (noun.turn is { } matched)
            {
                string sum = string.Join(" + ", matched.NounWeights.Select(word =>
                    $"{word.Noun} ({SpeakerName(word.Author)}) {Number(word.Weight)}"));
                lines.Add($"  Graph:    {sum} = {Number(matched.WeightedScore)}, noun rank {noun.index + 1}{(matched.Recalled ? ", picked" : ", not picked")}");
            }
            else
                lines.Add("  Graph:    shares no noun with the prompt");

            var said = noun.turn is { } byNoun ? (byNoun.Prompt, byNoun.Response) : (meaning.turn?.Prompt ?? string.Empty, meaning.turn?.Response ?? string.Empty);
            lines.Add($"  You said: {FirstLine(said.Item1)}");
            lines.Add($"  MaaS said: {FirstLine(said.Item2)}");

            if (meaning.turn is { } close)
            {
                string you = close.PromptSimilarity is { } p ? Number(p) : "none";
                string eve = close.ResponseSimilarity is { } r ? $"{Number(r)} × {Number(eveWeight)} = {Number(r * eveWeight)}" : "none";
                string place = meaning.index < 5
                    ? (close.Packed ? $"meaning rank {meaning.index + 1}, reaches {threshold}, picked" : $"meaning rank {meaning.index + 1}, below {threshold}")
                    : $"meaning rank {meaning.index + 1}, past the 5 closest";
                lines.Add($"  Meaning:  you {you} · MaaS {eve} → {Number(close.Similarity)}, {place}");
            }
            else
                lines.Add("  Meaning:  not among the 25 closest");
        }

        return string.Join("\n", lines);

    }

    // Each candidate as its calculation, one row per turn in the order Enrich sorted them, the recalled ones marked:
    // "#1  2023-05-26 14:35   2 × 1 = 2   + 1 × 0.5 = 0.5   = 2.5   recalled".
    public static string NounMatches(IReadOnlyList<NounCandidate> candidates, double eveWeight = 1.0)
    {
        if (candidates.Count == 0)
            return "No past turn shares a noun with the prompt.";

        var culture = CultureInfo.InvariantCulture;
        string Number(double value) => value.ToString("0.###", culture);
        var lines = new List<string>
        {
            $"score = (nouns you said) × 1 + (nouns only MaaS said) × {Number(eveWeight)}, sorted highest first",
            "",
            $"{"Rank",-5} {"Turn",-17} {"You",-14} {"Eve only",-18} {"Score",-7} Picked",
        };

        for (int index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            var yours = candidate.NounWeights.Where(noun => SpeakerName(noun.Author) == "you").ToArray();
            var eves = candidate.NounWeights.Where(noun => SpeakerName(noun.Author) == "MaaS").ToArray();
            string you = $"{yours.Length} × 1 = {yours.Length}";
            string eve = $"+ {eves.Length} × {Number(eveWeight)} = {Number(eves.Length * eveWeight)}";
            lines.Add($"{"#" + (index + 1),-5} {Shorten(candidate.DateTime, 17),-17} {you,-14} {eve,-18} {"= " + Number(candidate.WeightedScore),-7} {(candidate.Recalled ? "recalled" : "-")}");
        }

        lines.Add("");
        for (int index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            string nouns = string.Join(", ", candidate.NounWeights.Select(noun => $"{noun.Noun} ({SpeakerName(noun.Author)})"));
            lines.Add($"#{index + 1} {nouns}: {FirstLine(candidate.Prompt)}");
        }

        return string.Join("\n", lines);
    }

    private static string Ordinal(int number) => number switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{number}th" };

    private static string Shorten(string text, int length) => text.Length <= length ? text : text[..length];

    // Each of the top turns by meaning as its product and its comparison with the threshold.
    public static string Similar(Enrichment enrichment, double eveWeight)
    {
        var culture = CultureInfo.InvariantCulture;
        string threshold = enrichment.SimilarityThreshold?.ToString("0.###", culture) ?? "not read";
        if (enrichment.SimilarTurns.Count == 0)
            return $"No past turn was ranked by meaning. The threshold is {threshold}.";

        var lines = new List<string> { $"The closer of the two sides counts; packed when it reaches {threshold}." };
        foreach (var turn in enrichment.SimilarTurns)
        {
            string prompt = turn.PromptSimilarity?.ToString("0.###", culture) ?? "none";
            string response = turn.ResponseSimilarity is { } value
                ? $"{value.ToString("0.###", culture)} × {eveWeight.ToString("0.###", culture)} = {(value * eveWeight).ToString("0.###", culture)}"
                : "none";
            lines.Add($"{turn.DateTime} · {(turn.Packed ? "reaches the threshold" : "below the threshold")}");
            lines.Add($"    your prompt {prompt}; MaaS's response {response}; counts {turn.Similarity.ToString("0.###", culture)}");
            lines.Add($"    You said: {FirstLine(turn.Prompt)}");
        }

        return string.Join("\n", lines);
    }

    // The live run beside a run's record of the same question: each turn's score then and now, and what was packed then and now.
    public static string Compare(Enrichment live, Enrichment? recorded, string recordedPackedPrompt, string runLabel)
    {
        var culture = CultureInfo.InvariantCulture;
        var lines = new List<string> { $"Against {runLabel}." };
        if (recorded is null || (recorded.NounCandidates.Count == 0 && recorded.SimilarTurns.Count == 0 && recorded.PackedTurns.Count == 0))
        {
            bool same = string.Equals(recordedPackedPrompt.Trim(), live.EnrichedPrompt.Trim(), StringComparison.Ordinal);
            lines.Add("That run was recorded before trials kept how recall ranked, so only what it packed can be compared.");
            lines.Add($"The packed prompt is {(same ? "the same as" : "different from")} now's.");
            if (!same && recordedPackedPrompt.Length > 0)
                lines.Add("Then: " + recordedPackedPrompt);
            return string.Join("\n", lines);
        }

        lines.Add($"MaaS's words weighed {Number(recorded.EveWeight ?? RecallEveWeight.Default)} then and {Number(live.EveWeight ?? RecallEveWeight.Default)} now.");
        lines.Add("Noun matches, then → now:");
        var then = recorded.NounCandidates.ToDictionary(turn => turn.TurnId, StringComparer.Ordinal);
        var now = live.NounCandidates.ToDictionary(turn => turn.TurnId, StringComparer.Ordinal);
        foreach (string id in now.Keys.Concat(then.Keys).Distinct(StringComparer.Ordinal))
        {
            then.TryGetValue(id, out var before);
            now.TryGetValue(id, out var after);
            string when = (after ?? before)!.DateTime;
            lines.Add($"    {when} · {Score(before)} → {Score(after)}");
        }

        var packedThen = recorded.PackedTurns.Select(turn => turn.TurnId).ToHashSet(StringComparer.Ordinal);
        var packedNow = live.PackedTurns.Select(turn => turn.TurnId).ToHashSet(StringComparer.Ordinal);
        lines.Add("Packed:");
        foreach (var turn in live.PackedTurns.Concat(recorded.PackedTurns).DistinctBy(turn => turn.TurnId))
            lines.Add($"    {turn.DateTime} · {(packedThen.Contains(turn.TurnId) && packedNow.Contains(turn.TurnId) ? "then and now" : packedNow.Contains(turn.TurnId) ? "now only" : "then only")}");
        return string.Join("\n", lines);

        string Number(double value) => value.ToString("0.###", culture);
        string Score(NounCandidate? turn) => turn is null ? "not ranked" : $"{Number(turn.WeightedScore)}{(turn.Recalled ? " recalled" : string.Empty)}";
    }

    // The transcript items a packed prompt carries, in the order they were packed, each as when, what you said and what Eve said, read back out of
    // the prompt itself, so what a run packed shows even when nothing else of the run's ranking was kept. Where the run kept its ranking, each
    // item also carries the score and the reason it was packed.
    public static string PackedItems(string packedPrompt, Enrichment? recall = null)
    {
        var items = ReadPackedItems(packedPrompt);
        if (items.Count == 0)
            return "The packed prompt holds no past turn: MaaS was given the question and the instructions only.";

        var lines = new List<string> { $"{items.Count} past turn{(items.Count == 1 ? " was" : "s were")} packed, in this order:" };
        for (int index = 0; index < items.Count; index++)
        {
            var (when, you, eve) = items[index];
            lines.Add("");
            lines.Add($"{index + 1}. {when}");
            if (recall is not null && index < recall.PackedTurns.Count)
                lines.Add($"   Why:      {recall.PackedTurns[index].Score} · {recall.PackedTurns[index].Reason}");
            lines.Add($"   You said: {you}");
            lines.Add($"   MaaS said: {eve}");
        }
        return string.Join("\n", lines);
    }

    // Since packer v8 the past turns are a table's rows, a turn's two sides one after the other; before it the packed prompt was one line of " | "-joined
    // parts, a past turn a "**when, you said**:" part followed by an "**Eve said**:" part, or headed by the speakers' names when a benchmark names them.
    private static readonly System.Text.RegularExpressions.Regex SaidPart = new(@"^\*\*(?<when>.+), (?<who>[^,*]+) said\*\*: (?<text>.*)$", System.Text.RegularExpressions.RegexOptions.Singleline);
    private static readonly System.Text.RegularExpressions.Regex ReplyPart = new(@"^\*\*(?<who>[^,*]+) said\*\*: (?<text>.*)$", System.Text.RegularExpressions.RegexOptions.Singleline);

    public static IReadOnlyList<(string When, string You, string Eve)> ReadPackedItems(string packedPrompt)
    {
        // Since packer v9 each transcript is a memory of its own, its sides a line each, a pair to a turn.
        if (PackedMemories.Holds(packedPrompt))
            return PackedMemories.Read(packedPrompt).Where(memory => !memory.IsChunk).SelectMany(memory =>
            {
                var rows = memory.Rows;
                return Enumerable.Range(0, (rows.Count + 1) / 2)
                    .Select(pair => (rows[2 * pair].When, rows[2 * pair].Said, 2 * pair + 1 < rows.Count ? rows[2 * pair + 1].Said : string.Empty));
            }).ToArray();

        if (PackedTable.Holds(packedPrompt))
        {
            var rows = PackedTable.Rows(packedPrompt);
            return Enumerable.Range(0, (rows.Count + 1) / 2)
                .Select(pair => (rows[2 * pair].When, rows[2 * pair].Said, 2 * pair + 1 < rows.Count ? rows[2 * pair + 1].Said : string.Empty))
                .ToArray();
        }

        var parts = (packedPrompt ?? string.Empty).Split(" | ");
        var items = new List<(string, string, string)>();
        for (int index = 0; index < parts.Length; index++)
        {
            var said = SaidPart.Match(parts[index]);
            if (!said.Success)
                continue;
            var reply = index + 1 < parts.Length ? ReplyPart.Match(parts[index + 1]) : System.Text.RegularExpressions.Match.Empty;
            items.Add((said.Groups["when"].Value, said.Groups["text"].Value, reply.Success ? reply.Groups["text"].Value : string.Empty));
        }
        return items;
    }

    // The question's own nodes and edges, as the graph wrote them from its turn, then every past turn holding one of those nodes, best vector score
    // first and a turn with none last; the scores come from Enrich, the nodes from the trial's graph alone, so they show though Enrich failed.
    public static QuestionGraph GraphOf(TrialMemory memory, string questionPrompt, Enrichment? enrichment)
    {
        ArgumentNullException.ThrowIfNull(memory);
        string? asked = memory.TranscriptIdFor(true, questionPrompt, last: true);
        if (asked is null)
            return new QuestionGraph(null, [], [], []);

        var parts = memory.PartsOf(asked, TrialMemory.UserAuthor);
        var nodes = parts.Where(part => !part.IsEdge).Select(part => part.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var edges = parts.Where(part => part.IsEdge).Select(part => $"{part.Source} → {part.Type} → {part.Target}").ToArray();
        var wanted = nodes.ToHashSet(StringComparer.OrdinalIgnoreCase);

        double weight = enrichment?.EveWeight ?? 1.0;
        var meanings = enrichment is null ? new Dictionary<string, SimilarTurn>(StringComparer.Ordinal)
            : (enrichment.SimilarCandidates.Count > 0 ? enrichment.SimilarCandidates : enrichment.SimilarTurns)
                .GroupBy(turn => turn.TurnId, StringComparer.Ordinal).ToDictionary(turn => turn.Key, turn => turn.First(), StringComparer.Ordinal);
        var packed = (enrichment?.PackedTurns ?? []).Select((turn, index) => (turn.TurnId, index)).GroupBy(pair => pair.TurnId, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.First().index, StringComparer.Ordinal);

        var order = memory.Turns.Select((turn, index) => (turn.TranscriptId, index)).GroupBy(pair => pair.TranscriptId, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.First().index + 1, StringComparer.Ordinal);
        var turns = memory.Turns
            .Where(turn => turn.TranscriptId != asked)
            .Select(turn => (Turn: turn, Shared: memory.Parts
                .Where(part => part.TranscriptId == turn.TranscriptId && !part.IsEdge && wanted.Contains(part.Source))
                .Select(part => $"{part.Source} ({HistorySpeakerName(part.Author)})")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToArray()))
            // A turn sharing no noun still counts when recall scored it by meaning: it could have been packed, so it is a packable too.
            .Where(pair => pair.Shared.Length > 0 || meanings.ContainsKey(pair.Turn.TranscriptId))
            .Select(pair =>
            {
                meanings.TryGetValue(pair.Turn.TranscriptId, out var meaning);
                string verdict = enrichment is null ? string.Empty : packed.TryGetValue(pair.Turn.TranscriptId, out int at) ? $"packed {Ordinal(at + 1)}" : "not packed";
                return new MappedTranscript(
                    pair.Turn.Captured?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? pair.Turn.TranscriptId,
                    verdict, pair.Shared.Length > 0 ? string.Join(", ", pair.Shared) : "none, by meaning alone", meaning?.PromptSimilarity, meaning?.ResponseSimilarity, weight, meaning?.Similarity,
                    pair.Turn.Prompt, pair.Turn.Response)
                {
                    VectorRead = enrichment is not null,
                    Order = order[pair.Turn.TranscriptId],
                    UserParts = OwnParts(memory, pair.Turn.TranscriptId, TrialMemory.UserAuthor),
                    AssistantParts = OwnParts(memory, pair.Turn.TranscriptId, TrialMemory.EveAuthor),
                    Why = WhyNotPacked(enrichment, pair.Turn.TranscriptId, packed.ContainsKey(pair.Turn.TranscriptId), meaning)
                };
            })
            .OrderByDescending(turn => turn.Total.HasValue)
            .ThenByDescending(turn => turn.Total ?? 0)
            .ThenByDescending(turn => turn.SharedCount)
            .ToArray();
        return new QuestionGraph(asked, nodes, edges, turns);
    }

    // A benchmark's history is a user and an assistant, not the person and Eve.
    public static string HistorySpeakerName(string author)
        => string.Equals(author, "eve", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user";

    // One side's own nodes, then its edges as source → verb → target, as the graph wrote them from it; recall reads each side apart, so they are
    // kept apart.
    private static IReadOnlyList<string> OwnParts(TrialMemory memory, string transcriptId, string author)
        => memory.PartsOf(transcriptId, author).Select(part => part.IsEdge ? $"{part.Source} → {part.Type} → {part.Target}" : part.Source)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    // Why recall left a turn out, from what it recorded: the cap cut it, it lost the noun slots, its meaning fell under the bar, or recall never
    // ranked it. Empty for a packed turn or where recall's record was not read.
    public static string WhyNotPacked(Enrichment? enrichment, string transcriptId, bool packed, SimilarTurn? meaning)
    {
        if (packed || enrichment is null)
            return string.Empty;
        var culture = CultureInfo.InvariantCulture;
        if (enrichment.CutTurns.Any(turn => turn.TurnId == transcriptId))
            return $"past the cap of {enrichment.PackedTurnCap?.ToString(culture) ?? "the packed turns"}";
        // A turn recorded before the method existed ran both paths; vector recall, the only one since 1.2026.1123.1244, has no noun slots to lose.
        string method = (enrichment.RecallMethod ?? RecordedBoth).Trim().ToLowerInvariant();
        bool nounSlots = method != RecordedVector;
        if (nounSlots && enrichment.NounCandidates.FirstOrDefault(turn => turn.TurnId == transcriptId) is { Recalled: false })
            return $"past the {enrichment.NounCandidates.Count(turn => turn.Recalled).ToString(culture)} noun slots"
                + (meaning is not null && enrichment.SimilarityThreshold is { } bar && meaning.Similarity < bar ? $", and below the {bar.ToString("0.##", culture)} similarity bar" : string.Empty);
        if (method == RecordedKeyword)
            return "no noun slot, and keyword recall reads no meaning";
        if (meaning is not null && enrichment.SimilarityThreshold is { } threshold && meaning.Similarity < threshold)
            return $"below the {threshold.ToString("0.##", culture)} similarity bar";
        return meaning is null ? (nounSlots ? "not among the closest in meaning, and no noun slot" : "not among the closest in meaning") : "not chosen";
    }

    private const string RecordedVector = "vector";
    private const string RecordedKeyword = "keyword";
    private const string RecordedBoth = "both";

    // The recalled turns in the order a column of Responses' table asks for, the turn with no score last whichever way similarity runs.
    public static IReadOnlyList<MappedTranscript> Sort(IEnumerable<MappedTranscript> turns, TurnColumn column, bool descending)
    {
        var all = (turns ?? []).ToArray();
        if (column == TurnColumn.Similarity)
        {
            var scored = all.Where(turn => turn.Total.HasValue);
            var ordered = descending ? scored.OrderByDescending(turn => turn.Total) : scored.OrderBy(turn => turn.Total);
            return ordered.ThenBy(turn => turn.Order).Concat(all.Where(turn => !turn.Total.HasValue).OrderBy(turn => turn.Order)).ToArray();
        }
        Func<MappedTranscript, IComparable> key = column switch
        {
            TurnColumn.When => turn => turn.When,
            TurnColumn.Packed => turn => turn.Verdict.StartsWith("packed", StringComparison.Ordinal) ? "0 " + turn.Verdict : "1 " + turn.Verdict,
            TurnColumn.Shares => turn => turn.SharedCount,
            TurnColumn.UserSaid => turn => turn.You,
            TurnColumn.AssistantSaid => turn => turn.Eve,
            _ => turn => turn.Order
        };
        var sorted = descending ? all.OrderByDescending(key) : all.OrderBy(key);
        return sorted.ThenBy(turn => turn.Order).ToArray();
    }

    public static string SpeakerName(string author)
        => string.Equals(author, "eve", StringComparison.OrdinalIgnoreCase) ? "MaaS" : "you";

    private static string FirstLine(string text)
        => (text ?? string.Empty).ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "(nothing)";
}

// A trial user's question as its run recorded it, for the Enrichment page: the question asked, what Enrich packed, and how recall ranked,
// read from the question step's Stages. A trial user is the trial id and the question id, LongMemEvalHistory.UserIdFor.
public sealed record EnrichmentRunQuestion(string Prompt, string PackedPrompt, string RecallJson, DateTimeOffset? RecordedAt)
{
    private const int TrialIdLength = 15;

    public static (string TrialId, string QuestionId)? Split(string userId)
        => userId is { Length: > TrialIdLength + 1 } && userId.StartsWith(TrialRequests.TrialIdPrefix, StringComparison.Ordinal) && userId[TrialIdLength] == '-'
            ? (userId[..TrialIdLength], userId[(TrialIdLength + 1)..])
            : null;

    public static string Query(string trialId, string questionId)
        => $"{EveTables.TrialSteps} | where TrialId == {KustoText.Quote(trialId)} and Kind == '{EvaluationStepKinds.Spell(EvaluationStepKind.Question)}'" +
           $" | where tostring(Stages.benchmark.questionId) == {KustoText.Quote(questionId)} and isnotempty(Response)" +
           " | summarize arg_max(RecordedAt, Prompt, PackedPrompt, Stages) by StepNumber, Attempt | top 1 by RecordedAt desc" +
           " | project Prompt, PackedPrompt, Recall = tostring(Stages.turn.enrich.recall), RecordedAt," +
           " EnrichOutcome = tostring(Stages.turn.enrich.outcome), EnrichError = tostring(coalesce(Stages.turn.enrich.error, Stages.turn.enrich.reason))";

    public static EnrichmentRunQuestion? Read(IReadOnlyList<KustoRow> rows)
        => rows.Count == 0
            ? null
            : new EnrichmentRunQuestion(rows[0].Text("Prompt") ?? string.Empty, rows[0].Text("PackedPrompt") ?? string.Empty, rows[0].Text("Recall") ?? string.Empty, rows[0].Time("RecordedAt"))
            {
                EnrichOutcome = rows[0].Text("EnrichOutcome") ?? string.Empty,
                EnrichError = rows[0].Text("EnrichError") ?? string.Empty
            };

    // What the trial's Enrich stage did: enriched, failed or skipped, and why, as the question step recorded it.
    public string EnrichOutcome { get; init; } = string.Empty;
    public string EnrichError { get; init; } = string.Empty;

    // "Enrich failed, so Eve was given the question alone, as Ephemeral is: ...", "Enrich ran and packed 2 past turns", or "Enrich was skipped: ..."
    public string EnrichLine(int packedTurns)
        => EnrichOutcome switch
        {
            "failed" => "Enrich failed, so MaaS was given the question alone, as Ephemeral is" + (EnrichError.Length > 0 ? ": " + EnrichError : "."),
            "skipped" => "Enrich was skipped" + (EnrichError.Length > 0 ? ": " + EnrichError : "."),
            "enriched" => packedTurns == 0
                ? "Enrich ran and packed no past turn: nothing it found passed the noun match or the similarity threshold."
                : $"Enrich ran and packed {packedTurns.ToString(CultureInfo.InvariantCulture)} past turn{(packedTurns == 1 ? string.Empty : "s")}.",
            _ => "The trial recorded no Enrich stage for this question."
        };

    // The recorded ranking, or null for a run recorded before trials kept it.
    public Enrichment? Recall()
    {
        if (RecallJson.Trim().Length == 0)
            return null;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(RecallJson);
            return EnrichClient.ReadRecallRecord(document.RootElement.Clone(), Prompt, PackedPrompt);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}

// One past turn the question's nodes reach: when it was said, whether it was packed, the nodes it shares, both vector scores and the total.
public sealed record MappedTranscript(string When, string Verdict, string Graph, double? PromptSimilarity, double? ResponseSimilarity, double EveWeight, double? Total, string You, string Eve)
{
    // How many of the prompt's nouns the turn shares; none for a turn found by meaning alone.
    public int SharedCount => Graph.Length == 0 || Graph.StartsWith("none", StringComparison.Ordinal) ? 0 : Graph.Split(", ").Length;

    // Where the turn sits in the conversation, first said first.
    public int Order { get; init; }

    // Each side's own nouns, then its edges as source → verb → target.
    public IReadOnlyList<string> UserParts { get; init; } = [];
    public IReadOnlyList<string> AssistantParts { get; init; } = [];

    // Why recall left it out; empty when it was packed or recall's record was not read.
    public string Why { get; init; } = string.Empty;

    // Whether Enrich's vector scores were read at all, so a turn without one says why.
    public bool VectorRead { get; init; } = true;

    // "Meaning: your line 0.81, Eve's reply 0.70 × 0.5 = 0.35, the turn counts the larger, 0.81"; rounded to two places, which is all a reader compares.
    public string Calculation
    {
        get
        {
            var culture = CultureInfo.InvariantCulture;
            if (Total is not { } total)
                return VectorRead ? "Meaning: not among the 25 turns closest to the question, so no score" : "Meaning: no score, Enrich has not ranked past turns";
            string prompt = PromptSimilarity is { } p ? p.ToString("0.00", culture) : "none";
            string response = ResponseSimilarity is { } r
                ? $"{r.ToString("0.00", culture)} × {EveWeight.ToString("0.##", culture)} = {(r * EveWeight).ToString("0.00", culture)}"
                : "none";
            return $"Meaning: user line {prompt}, assistant reply {response}, the turn counts the larger, {total.ToString("0.00", culture)}";
        }
    }
}

// The question's turn in the trial's graph, its nodes and edges, and the past turns those nodes reach; a null turn when the question is not in
// the trial's transcript.
// A column of the recalled turns' table on Responses, each sortable by pressing its heading.
public enum TurnColumn { Order, When, Packed, Shares, Similarity, UserSaid, AssistantSaid }

public sealed record QuestionGraph(string? QuestionTurnId, IReadOnlyList<string> Nodes, IReadOnlyList<string> Edges, IReadOnlyList<MappedTranscript> Turns);


// One word as fnParse tagged it: every part any lexicon gives it, and whether the lexicons, the stop list or nothing decided that.
public sealed record ParsedWord(int Sentence, int Position, string Word, IReadOnlyList<string> Tags, TagSource Source)
{
    public bool IsNoun => QuestionWords.IsNoun(Tags);

    public bool IsVerb => Tags.Any(QuestionWords.VerbTags.Contains);
}

// A badge on the Graph box: the word, whether it became a node or an edge, and, when it did not, why.
public sealed record WordBadge(string Word, bool Kept, string Why);

// A verb's badge: the nouns either side of it when it made an edge, or why it made none.
public sealed record VerbBadge(string Verb, string? Source, string? Target, string Why)
{
    public bool Kept => Source is not null && Target is not null;
}

// Every word of the question as a badge, so a word left out says why rather than vanishing; the noun and edge rules are the update policy's, as in
// DataExplorerTables' NounQuery and EdgeQuery: a noun or name is a node, and a verb is an edge from the nearest noun before it to the nearest after it.
public static class QuestionWords
{
    // Nouns alone, names left out: a place is found by its own rule, and a name is no thing a turn is about.
    public static readonly IReadOnlyList<string> NounParts = ["NOUN"];
    public static readonly IReadOnlyList<string> VerbParts = ["VERB", "AUX"];
    public static readonly IReadOnlySet<string> NounTags = new HashSet<string>(NounParts, StringComparer.Ordinal);
    public static readonly IReadOnlySet<string> VerbTags = new HashSet<string>(VerbParts, StringComparer.Ordinal);

    // The parts of grammar the noun rule keeps out: a word any lexicon gives one of these is not a thing to remember.
    public static readonly IReadOnlyList<string> GrammarParts = ["AUX", "DET", "PRON", "ADP", "CCONJ", "SCONJ", "PART"];
    public static readonly IReadOnlySet<string> GrammarTags = new HashSet<string>(GrammarParts, StringComparer.Ordinal);

    // fnParse's Tags hold any of these parts: the one test every reader of fnParse asks, in Data Explorer and in the function app alike.
    public static string TagsInclude(IReadOnlyList<string> parts)
        => $"array_length(set_intersect(Tags, dynamic([{Quoted(parts)}]))) > 0";

    // A noun that no lexicon also calls a word of grammar: Wiktionary has a noun for and, in, is, a and we ("no ifs, ands or buts"), and each is
    // grammar to Treebank. The rule Nodes, Edges, compounds and recall all ask.
    public static string IsNounKql => $"{TagsInclude(NounParts)} and array_length(set_intersect(Tags, dynamic([{Quoted(GrammarParts)}]))) == 0";

    public static bool IsNoun(IEnumerable<string> tags)
    {
        var all = (tags ?? []).ToArray();
        return all.Any(NounTags.Contains) && !all.Any(GrammarTags.Contains);
    }

    private static string Quoted(IReadOnlyList<string> parts) => string.Join(", ", parts.Select(part => "\"" + part + "\""));

    // Each distinct word once, in the order first said: a noun or name kept, anything else with its tag and where the tag came from.
    public static IReadOnlyList<WordBadge> Nouns(IReadOnlyList<ParsedWord> words)
        => (words ?? []).GroupBy(word => word.Word, StringComparer.Ordinal).Select(group => group.First())
            .Select(word => word.IsNoun
                ? new WordBadge(word.Word, true, string.Empty)
                : new WordBadge(word.Word, false, $"{TagNames(word.Tags)}, {TaggedBy(word)}"))
            .ToArray();

    public static IReadOnlyList<VerbBadge> Verbs(IReadOnlyList<ParsedWord> words)
    {
        var all = (words ?? []).ToArray();
        return all.Where(word => word.IsVerb).Select(verb =>
        {
            var nouns = all.Where(word => word.Sentence == verb.Sentence && word.IsNoun).ToArray();
            string? source = nouns.Where(noun => noun.Position < verb.Position).OrderByDescending(noun => noun.Position).FirstOrDefault()?.Word;
            string? target = nouns.Where(noun => noun.Position > verb.Position).OrderBy(noun => noun.Position).FirstOrDefault()?.Word;
            string why = (source, target) switch
            {
                (null, null) => "no noun before or after it in its sentence",
                (null, _) => "no noun before it in its sentence",
                (_, null) => "no noun after it in its sentence",
                _ => string.Empty
            };
            return new VerbBadge(verb.Word, source, target, why);
        }).ToArray();
    }

    // Every word of the prompt that is neither a kept noun nor the verb of a kept edge, each with why, so the nodes and edges rows hold only what
    // recall uses.
    public static IReadOnlyList<WordBadge> Unused(IReadOnlyList<WordBadge> nouns, IReadOnlyList<VerbBadge> verbs)
    {
        var edgeVerbs = (verbs ?? []).Where(verb => verb.Kept).Select(verb => verb.Verb).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (nouns ?? []).Where(word => !word.Kept && !edgeVerbs.Contains(word.Word))
            .Select(word => (verbs ?? []).FirstOrDefault(verb => !verb.Kept && string.Equals(verb.Verb, word.Word, StringComparison.OrdinalIgnoreCase)) is { } verb
                ? word with { Why = $"{word.Why}; {verb.Why}" }
                : word)
            .ToArray();
    }

    // The UD tag in plain words, so "AUX" reads as what it claims the word is.
    public static string TagName(string tag) => tag switch
    {
        "NOUN" => "noun",
        "PROPN" => "name",
        "VERB" => "verb",
        "AUX" => "helper verb",
        "PRON" => "pronoun",
        "DET" => "determiner",
        "ADP" => "preposition",
        "ADJ" => "adjective",
        "ADV" => "adverb",
        "CCONJ" or "SCONJ" => "conjunction",
        "PART" => "particle",
        "NUM" => "number",
        "INTJ" => "interjection",
        "" => "untagged",
        _ => "other (" + tag + ")"
    };

    // Every part a word has, in plain words, or untagged when it has none.
    public static string TagNames(IReadOnlyList<string> tags)
        => tags.Count == 0 ? TagName(string.Empty) : string.Join(" or ", tags.Select(TagName).Distinct(StringComparer.Ordinal));

    public static string TaggedBy(ParsedWord word) => word.Source switch
    {
        TagSource.Lexicon => "as the lexicons give it",
        TagSource.NotGiven => "the fnParse in Data Explorer gives each word one part; Deploy All brings the one that gives every part",
        TagSource.Excluded => "on the exclusion list, so left out whatever the lexicons say",
        _ => "in none of the four lexicons"
    };
}
