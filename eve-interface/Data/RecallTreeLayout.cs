using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// One branch of a turn's recall tree: the prompt word, what it met in the turn, and how thick its line is drawn for what it added to the Word Sum.
public sealed record RecallTreeBranch(string Word, string WordDetail, string Match, string MatchDetail, double Thickness, bool Leads);

// Why a turn surfaced, as a tree from the prompt through each word and what the word met to the turn, each line as thick as what that word added.
public static class RecallTreeLayout
{
    public const double Thinnest = 1;
    public const double Thickest = 8;

    // Thickest for the word that added most, the rest in proportion; every branch at the thinnest from a record with no weights.
    public static IReadOnlyList<RecallTreeBranch> Branches(PackRanking ranking)
    {
        var terms = ranking.Ordered;
        double most = terms.Select(term => term.Weighted ?? 0).DefaultIfEmpty(0).Max();
        return terms.Select((term, index) =>
        {
            double added = term.Weighted ?? 0;
            double thickness = most > 0 ? Thinnest + (Thickest - Thinnest) * added / most : Thinnest;
            string share = term.Share is double percent ? $"{percent.ToString("0.##", CultureInfo.InvariantCulture)}% of turns · ×{term.Weight?.ToString("0.000", CultureInfo.InvariantCulture)}" : string.Empty;
            string kind = term.Match.Contains('>') ? term.Match[(term.Match.IndexOf('>') + 1)..] : term.Match;
            return new RecallTreeBranch(term.Word, share, $"{kind} {PackRanking.Score(term.Similarity)}", term.Matched, Math.Round(thickness, 2), index == 0 && most > 0);
        }).ToArray();
    }
}
