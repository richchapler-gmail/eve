using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One prompt word's best match in a past turn, as RankTurns scored it, and the pair that matched, "Noun>Noun" or "Location>Sentence".
public sealed record TermScore(string Word, double Similarity, string Match)
{
    // The share of turns the word clears the bar in, as a percent, and its weight, one over that share; null from an older fnPack.
    public double? Share { get; init; }
    // What in the turn the word met, "england" for european by Within; empty from an older fnPack.
    public string Matched { get; init; } = string.Empty;
    // Which of the turn's four texts it met it in, "Prompt Summary"; empty from an older recall.
    public string Lane { get; init; } = string.Empty;
    public double? Weight { get; init; }

    // What the word adds to the Word Sum: its score times its weight.
    public double? Weighted => Weight is double weight ? Similarity * weight : null;
}

// How RankTurns ranked one turn: Score By Word, each word's score times its weight, added up as the Word Sum it ranks by; an older fnPack ranked by
// Coverage, how many words are over the bar, then Score By Sentence.
// eve-documentation/DECISIONS.md#decision-recall-ranks-a-turn-by-its-word-sum
public sealed record PackRanking(IReadOnlyList<TermScore> Terms, int Hits, int Words, double? Sentence, double Bar)
{
    public const string ScoreByWord = "Score By Word";
    public const string Coverage = "Coverage";
    public const string ScoreBySentence = "Score By Sentence";
    public const string WordSumName = "Word Sum";

    // What RankTurns ranked the turn by, null from an fnPack that ranked by Coverage.
    public double? WordSum { get; init; }

    public bool IsHit(TermScore term) => term.Similarity >= Bar;

    // How RankTurns ranked one turn it returned, wherever a turn is drawn; none from an fnPack that sent no words.
    public static PackRanking? Of(maas.Providers.PackedTurn turn, double bar)
        => turn.Terms.Count > 0
            ? new PackRanking(turn.Terms, turn.Hits ?? turn.Terms.Count(term => term.Similarity >= bar), 0, turn.SentenceSimilarity, bar) { WordSum = turn.WordSum }
            : null;

    // The best word first, so the word that found the turn leads.
    public IReadOnlyList<TermScore> Ordered => Terms.OrderByDescending(term => term.Weighted ?? term.Similarity).ThenBy(term => term.Word, StringComparer.Ordinal).ToArray();

    // "1 of 2": of the prompt's words, how many found the turn over the bar; the words RankTurns scored when the prompt's count is not known.
    public string CoverageText => $"{Hits.ToString(CultureInfo.InvariantCulture)} of {Math.Max(Words, Terms.Count).ToString(CultureInfo.InvariantCulture)}";

    public string SentenceText => Sentence is double sentence ? Score(sentence) : "none";

    public static string Score(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    // The line as words, for a hover or a copy: "Score By Word: maria 1.000, european 0.312 · Coverage: 1 of 2 · Score By Sentence: 0.405".
    public string Text => WordSum is double sum
        ? $"{ScoreByWord}: {string.Join(", ", Ordered.Select(TermText))} · {WordSumName}: {Score(sum)}"
        : $"{ScoreByWord}: {string.Join(", ", Ordered.Select(term => $"{term.Word} {Score(term.Similarity)}"))} · {Coverage}: {CoverageText} · {ScoreBySentence}: {SentenceText}";

    // "european 1.000 × 1.0417", the score and the weight it is multiplied by; the score alone from an older fnPack.
    public static string TermText(TermScore term)
        => term.Weight is double weight ? $"{term.Word} {Score(term.Similarity)} × {weight.ToString("0.0000", CultureInfo.InvariantCulture)}" : $"{term.Word} {Score(term.Similarity)}";

    // The pill's hover: each piece of its sum on a line of its own, said in a few words.
    public static string PillExplanation(TermScore term)
    {
        var lines = new List<string>
        {
            $"'{term.Word}': the word in the prompt",
            $"→ '{MatchedOf(term)}': what it met in {LaneOf(term)}",
            $"{Score(term.Similarity)}: how close their meanings are, 1 being the same",
        };
        if (term.Weight is double weight)
        {
            string share = term.Share is double found ? $"1 over the {found.ToString("0.##", CultureInfo.InvariantCulture)}% of turns it is found in" : "rarer words weigh more";
            lines.Add($"× {weight.ToString("0.0000", CultureInfo.InvariantCulture)}: its weight, {share}");
            lines.Add($"= {Weighted(term)}: what it adds to the score");
        }
        return string.Join("\n", lines);
    }

    // "1.000 × 0.0100": the word's score times its weight, as the pill works it.
    public static string PillMath(TermScore term)
        => Score(term.Similarity) + (term.Weight is double weight ? " × " + weight.ToString("0.0000", CultureInfo.InvariantCulture) : string.Empty);

    public static string LaneOf(TermScore term) => term.Lane.Length > 0 ? term.Lane : "Transcript";

    public static string MatchedOf(TermScore term) => term.Matched.Length > 0 ? term.Matched : "the words";

    // "0.0100": what one word adds to the Word Sum, its score times its weight; empty from an older recall.
    public static string Weighted(TermScore term)
        => term.Weighted is double weighted ? weighted.ToString("0.0000", CultureInfo.InvariantCulture) : string.Empty;

    // "european is found in 0.96% of turns", for a word's hover; found means at the rarity bar or closer.
    public static string ShareText(TermScore term)
        => term.Share is double share ? $"{term.Word} is found in {share.ToString("0.##", CultureInfo.InvariantCulture)}% of turns, so it weighs 1 / {share.ToString("0.##", CultureInfo.InvariantCulture)}" : term.Word;
}
