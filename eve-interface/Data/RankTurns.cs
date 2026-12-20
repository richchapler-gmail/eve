using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One past turn of the asking user, as recall reads it to rank and to walk back from.
public sealed record SaidTurn(string TurnId, DateTimeOffset? Timestamp, string TimestampText, string ConversationId, string PreviousTurnId, string Prompt, string Response, bool? Answered)
{
    public bool CanBeEvidence => Answered != false;

    // Each speaker's facts as embed_turn's model boiled them down; empty on a turn built before summaries.
    public string PromptSummary { get; init; } = string.Empty;
    public string ResponseSummary { get; init; } = string.Empty;

    // The person's name as the turn recorded it, so a packed memory says who said it; empty on a turn recorded without one.
    public string UserName { get; init; } = string.Empty;
}

// One prompt word's score against a past turn, by one pair: query_transcript's pile, or a place inside the prompt's place.
// Lane names which of the turn's four texts scored it, the Prompt's or the Response's words or summary; empty for a place found inside the prompt's.
public sealed record PileScore(string TurnId, string Match, string Noun, string Matched, double Similarity, double? PromptSimilarity, double? ResponseSimilarity, string Lane = "");

// One prompt word with the vector embed_text gave it.
public sealed record PromptWord(string Noun, string Kind, JsonNode? Embedding, string EmbeddingError);

// The settings a turn is ranked with: the bar, how many turns are packed, Eve's weight, how many turns before each are packed with it, the bar a
// word must clear to count as found when its rarity is weighed, and how many deviations over the mean Word Sum a packed turn must stand, zero for none.
public sealed record RankSettings(double Bar, int Cap, double EveWeight, int TurnsBefore, double RarityBar = 0.9, double PackDeviations = 0);

// What recall read for one prompt, from the small Data Explorer functions enrich_prompt called in turn.
public sealed record RankInputs(
    IReadOnlyList<PromptWord> Words,
    IReadOnlyList<string> PromptNouns,
    IReadOnlyList<SaidTurn> Said,
    IReadOnlyList<PileScore> Pile,
    IReadOnlyList<(string TurnId, string Entity, string Within)> Within,
    IReadOnlyList<(string Noun, string Within)> PromptWithin,
    IReadOnlyList<(string TurnId, string Place)> Places,
    RankSettings Settings)
{
    // Each noun's Noun Share, the lexicons calling it a noun over those that know it; a word not in it, a place among them, counts whole.
    public IReadOnlyDictionary<string, double> NounShares { get; init; } = new Dictionary<string, double>(System.StringComparer.Ordinal);

    public double ShareOf(string noun) => NounShares.TryGetValue(noun, out double share) ? share : 1.0;
}

// rank_turns: which past turns a prompt packs and why, ranked by each turn's Word Sum, in C# beside the steps that read for it rather than inside one
// Data Explorer query. It writes the rows fnPack wrote, so everything that read fnPack reads it. eve-documentation/DECISIONS.md#decision-orchestration-lives-in-the-function-app
public static class RankTurns
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private sealed record Meaning(
        string TurnId, int Hits, IReadOnlyList<string> HitWords, int Coverage, double WordSum, JsonArray Terms, PileScore Best, double? Sentence)
    {
        public int Rank { get; set; }
    }

    private sealed record Pick(string TurnId, int PackOrder, bool Packed, string Place);

    public static List<JsonObject> Rank(RankInputs inputs)
    {
        var settings = inputs.Settings;
        var said = inputs.Said.GroupBy(turn => turn.TurnId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var evidence = said.Values.Where(turn => turn.CanBeEvidence).Select(turn => turn.TurnId).ToHashSet(StringComparer.Ordinal);

        // A place inside the prompt's place is found by the prompt's word for it at 1.0: eve-documentation/DECISIONS.md#decision-a-place-within-the-prompts-place-is-a-hit
        var withinPile = inputs.Within.Where(row => evidence.Contains(row.TurnId))
            .Join(inputs.PromptWithin, row => row.Within, prompt => prompt.Within, (row, prompt) => (row.TurnId, prompt.Noun, row.Entity), StringComparer.Ordinal)
            .GroupBy(row => (row.TurnId, row.Noun))
            .Select(group => new PileScore(group.Key.TurnId, $"{TranscriptEntities.LocationKind}>{PackFunction.WithinMatch}", group.Key.Noun, group.First().Entity, 1.0, null, null));

        var byTerm = inputs.Pile.Concat(withinPile)
            .GroupBy(score => (score.TurnId, score.Noun))
            .Select(group => group.OrderByDescending(score => score.Similarity).First())
            .ToList();

        // Each word's weight is one over the share of turns, as a percent, that it clears the rarity bar in: eve-documentation/DECISIONS.md#decision-recall-ranks-a-turn-by-its-word-sum
        int turnCount = byTerm.Select(score => score.TurnId).Distinct(StringComparer.Ordinal).Count();
        var weights = byTerm.GroupBy(score => score.Noun, StringComparer.Ordinal).ToDictionary(group => group.Key, group =>
        {
            int found = group.Where(score => score.Similarity >= settings.RarityBar).Select(score => score.TurnId).Distinct(StringComparer.Ordinal).Count();
            double share = Math.Round(100.0 * Math.Max(found, 1) / Math.Max(turnCount, 1), 2);
            // Rarer counts more, and a word the lexicons doubt is a noun counts less: eve-documentation/DECISIONS.md#decision-a-noun-counts-as-much-as-the-lexicons-agree
            return (Share: share, Weight: Math.Round(inputs.ShareOf(group.Key) / share, 6));
        }, StringComparer.Ordinal);
        var sentence = inputs.Pile.Where(score => score.Match.EndsWith(">" + TranscriptQueryFunction.SentenceMatch, StringComparison.Ordinal))
            .GroupBy(score => score.TurnId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Max(score => score.Similarity), StringComparer.Ordinal);

        var meanings = byTerm.GroupBy(score => score.TurnId, StringComparer.Ordinal).Select(group =>
        {
            var hits = group.Where(score => score.Similarity >= settings.Bar).Select(score => score.Noun).Distinct(StringComparer.Ordinal).ToList();
            double sum = Math.Round(group.Sum(score => score.Similarity * weights[score.Noun].Weight), 4);
            var terms = new JsonArray(group.Select(score => (JsonNode?)new JsonObject
            {
                ["Word"] = score.Noun,
                ["Similarity"] = score.Similarity,
                ["Match"] = score.Match,
                ["Matched"] = score.Matched,
                ["Lane"] = score.Lane,
                ["Share"] = weights[score.Noun].Share,
                ["Weight"] = weights[score.Noun].Weight,
            }).ToArray());
            var best = group.OrderByDescending(score => score.Similarity).First();
            return new Meaning(group.Key, group.Count(score => score.Similarity >= settings.Bar), hits, hits.Count, sum, terms, best,
                sentence.TryGetValue(group.Key, out double close) ? close : null);
        }).OrderByDescending(meaning => meaning.WordSum).ThenBy(meaning => meaning.TurnId, StringComparer.Ordinal).ToList();
        for (int index = 0; index < meanings.Count; index++)
            meanings[index].Rank = index + 1;
        var meaningOf = meanings.ToDictionary(meaning => meaning.TurnId, StringComparer.Ordinal);

        // The line a picked turn's Word Sum must reach, mean plus the deviations over every scored turn; none at zero deviations.
        double? line = settings.PackDeviations > 0 && meanings.Count > 0 ? PackLine(meanings.Select(meaning => meaning.WordSum).ToList(), settings.PackDeviations) : null;
        bool UnderLine(Meaning meaning) => line is double least && meaning.WordSum < least;

        // Meaning's picks first, then a place's, in meaning's order, one cap for both, so a place never pushes out a turn that cleared the bar.
        var meaningPicks = meanings.Where(meaning => meaning.Best.Similarity >= settings.Bar && !UnderLine(meaning)).Select(meaning => (meaning.TurnId, Rank: meaning.Rank, Place: "", ByPlace: false));
        var picked = meaningPicks.Select(pick => pick.TurnId).ToHashSet(StringComparer.Ordinal);
        var placePicks = inputs.Places.Where(place => evidence.Contains(place.TurnId) && !picked.Contains(place.TurnId))
            .GroupBy(place => place.TurnId, StringComparer.Ordinal)
            .Select(group => (TurnId: group.Key, Rank: meaningOf.TryGetValue(group.Key, out var meaning) ? meaning.Rank : 1000000, Place: group.First().Place, ByPlace: true));
        var picks = meaningPicks.Concat(placePicks)
            .OrderBy(pick => pick.ByPlace).ThenBy(pick => pick.Rank).ThenBy(pick => pick.TurnId, StringComparer.Ordinal)
            .Select((pick, index) => new Pick(pick.TurnId, index + 1, index + 1 <= settings.Cap, pick.Place))
            .ToDictionary(pick => pick.TurnId, StringComparer.Ordinal);

        var leadIns = picks.Values.Where(pick => pick.Packed)
            .SelectMany(pick => WalkBack(pick.TurnId, said, settings.TurnsBefore).Select(step => (step.TurnId, Precedes: pick.TurnId, step.Hop, pick.PackOrder)))
            .ToList();

        var chosen = meanings.Where(meaning => meaning.Rank <= PackFunction.MeaningShown || meaning.Best.Similarity >= settings.Bar).Select(meaning => meaning.TurnId)
            .Concat(picks.Keys).Distinct(StringComparer.Ordinal).ToList();

        var rows = new List<JsonObject>();
        foreach (var word in inputs.Words)
        {
            rows.Add(new JsonObject
            {
                ["SortKey"] = 0L,
                ["Outcome"] = PackFunction.NounOutcome,
                ["Noun"] = word.Noun,
                ["Embedding"] = word.Embedding?.DeepClone(),
                ["EmbeddingError"] = word.EmbeddingError,
            });
        }
        foreach (string turnId in chosen)
        {
            picks.TryGetValue(turnId, out var pick);
            if (Row(turnId, string.Empty, null, pick?.PackOrder, pick?.Packed ?? false, pick?.Place ?? string.Empty) is { } row)
                rows.Add(row);
        }
        foreach (var leadIn in leadIns)
        {
            if (Row(leadIn.TurnId, leadIn.Precedes, leadIn.Hop, leadIn.PackOrder, true, string.Empty) is { } row)
                rows.Add(row);
        }

        var nouns = new JsonArray(inputs.PromptNouns.Select(noun => (JsonNode?)noun).ToArray());
        foreach (var row in rows)
        {
            row["Bar"] = settings.Bar;
            row["Cap"] = settings.Cap;
            row["EveWeight"] = settings.EveWeight;
            row["Nouns"] = nouns.DeepClone();
            row["Before"] = settings.TurnsBefore;
            row["RarityBar"] = settings.RarityBar;
            row["PackDeviations"] = settings.PackDeviations;
            row["PackLine"] = line;
        }
        return rows.OrderBy(row => row["SortKey"]!.GetValue<long>()).ThenBy(row => row["Noun"]?.GetValue<string>() ?? string.Empty, StringComparer.Ordinal).ToList();

        JsonObject? Row(string turnId, string precedes, int? hop, int? packOrder, bool packed, string place)
        {
            if (!said.TryGetValue(turnId, out var turn))
                return null;
            meaningOf.TryGetValue(turnId, out var meaning);
            string outcome = precedes.Length > 0 ? PackOutcome.TurnBefore : packed ? PackOutcome.Packed : packOrder is not null ? PackOutcome.Cut : PackOutcome.NotPicked;
            string matchedBy = meaning is null ? string.Empty
                : $"{meaning.Best.Match} {meaning.Best.Noun}{(meaning.Best.Matched.Length > 0 ? " to " + meaning.Best.Matched : string.Empty)}{(meaning.Hits > 1 ? $", {meaning.Hits} hits: {string.Join(", ", meaning.HitWords)}" : string.Empty)}";
            string similarity = meaning is null ? string.Empty : Text(meaning.Best.Similarity);
            string pickedFor = place.Length > 0 ? $"the location {place}, which the prompt names" : $"meaning {similarity} by {matchedBy}, at or over the bar {Text(settings.Bar)}";
            string reason = outcome switch
            {
                PackOutcome.TurnBefore => $"{(hop == 1 ? "the turn before " : $"{hop} turns before ")}{precedes}, packed with it so it reads with what led to it",
                PackOutcome.Packed => $"packed {packOrder} of {settings.Cap}: {pickedFor}",
                PackOutcome.Cut => $"cut, picked {packOrder} with a cap of {settings.Cap}: {pickedFor}",
                _ when meaning is not null && UnderLine(meaning) && meaning.Best.Similarity >= settings.Bar
                    => $"Word Sum {Text(meaning.WordSum)} under the line {Text(line!.Value)}, the mean plus {Text(settings.PackDeviations)} standard deviations",
                _ => meaning is null ? string.Empty : $"meaning {similarity} by {matchedBy}, under the bar {Text(settings.Bar)}",
            };
            long sortKey = packOrder is int order ? order * 10 + (outcome == PackOutcome.TurnBefore ? hop ?? 0 : 0) : 1000 + (meaning?.Rank ?? 500);
            return new JsonObject
            {
                ["SortKey"] = sortKey,
                ["Outcome"] = outcome,
                ["Reason"] = reason,
                ["TurnId"] = turnId,
                ["Timestamp"] = turn.TimestampText,
                ["Prompt"] = turn.Prompt,
                ["Response"] = turn.Response,
                ["PromptSummary"] = turn.PromptSummary,
                ["ResponseSummary"] = turn.ResponseSummary,
                ["Precedes"] = precedes,
                ["Hop"] = hop,
                ["PackOrder"] = packOrder,
                ["Noun"] = meaning?.Best.Noun,
                ["MeaningRank"] = meaning?.Rank,
                ["Similarity"] = meaning?.Best.Similarity,
                ["PromptSimilarity"] = meaning?.Best.PromptSimilarity,
                ["ResponseSimilarity"] = meaning?.Best.ResponseSimilarity,
                ["Hits"] = meaning?.Hits,
                ["Coverage"] = meaning?.Coverage,
                ["WordSum"] = meaning?.WordSum,
                ["Terms"] = meaning?.Terms.DeepClone(),
                ["SentenceSimilarity"] = meaning?.Sentence,
            };
        }
    }

    // The turns before one packed turn, nearest first: the turn it recorded following, or else the latest earlier one in its conversation, as
    // many as asked. eve-documentation/DECISIONS.md#decision-a-turn-records-the-turn-before-it
    public static IReadOnlyList<(string TurnId, int Hop)> WalkBack(string turnId, IReadOnlyDictionary<string, SaidTurn> said, int turnsBefore)
    {
        var walked = new List<(string, int)>();
        if (!said.TryGetValue(turnId, out var at))
            return walked;
        for (int hop = 1; hop <= Math.Min(turnsBefore, RecallPrecedingTurns.Most); hop++)
        {
            SaidTurn? before = at.PreviousTurnId.Length > 0
                ? said.GetValueOrDefault(at.PreviousTurnId)
                : said.Values.Where(turn => turn.ConversationId == at.ConversationId && turn.Timestamp < at.Timestamp)
                    .OrderByDescending(turn => turn.Timestamp).FirstOrDefault();
            if (before is null)
                break;
            walked.Add((before.TurnId, hop));
            at = before;
        }
        return walked;
    }

    // The mean of the Word Sums plus that many population standard deviations, rounded as a Word Sum is.
    public static double PackLine(IReadOnlyList<double> wordSums, double deviations)
    {
        double mean = wordSums.Average();
        double spread = Math.Sqrt(wordSums.Sum(sum => (sum - mean) * (sum - mean)) / wordSums.Count);
        return Math.Round(mean + deviations * spread, 4);
    }

    private static string Text(double value) => value.ToString("R", Invariant);
}
