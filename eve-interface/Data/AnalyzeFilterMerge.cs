using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// Where the filter rows are merged, and the only place: a row surfaces a score and the gate is decided here, with each threshold's heuristic version named.
// Written for several filter rows though `substance` is the only one: eve-documentation/DECISIONS.md#decision-analyze-filter-rows-are-merged-in-one-place.
public static class AnalyzeFilterMerge
{
    public const string Substance = AnalyzeHeuristics.Substance;

    // Every score on one scale, 0% to 100% with no decimals, in one function so the Analyze cell, the
    // merge line and the vote cannot drift apart.
    public static string Percent(double score)
        => $"{Math.Round(score).ToString("0", CultureInfo.InvariantCulture)}%";

    // Every filter row must vote to shut the gate, because asking and finding nothing costs a query while
    // not asking costs the answer; a reading with no filter rows is open, so Analyze never silently stops asking.
    public static AnalyzeMerge Merge(PromptAnalysis analysis)
    {
        var votes = new List<AnalyzeFilterVote>();

        foreach (var entry in AnalyzeMap.WithPurpose(AnalyzePurpose.Filtering))
        {
            var finding = analysis.Findings
                .Where(candidate => string.Equals(candidate.Question, entry.Question, StringComparison.OrdinalIgnoreCase))
                .OrderBy(candidate => candidate.Rank)
                .FirstOrDefault();

            if (finding is null)
                continue;

            votes.Add(Vote(
                entry.Question,
                finding,
                analysis.VersionFor(entry.Question),
                analysis.UnreadFor(entry.Question)));
        }

        // HALF A GATE IS NOT A GATE. Every filter row the map declares has to have voted and every
        // vote has to shut, so a reading that carried only one of them still asks.
        bool shut = votes.Count == AnalyzeMap.WithPurpose(AnalyzePurpose.Filtering).Count
            && votes.All(vote => vote.Shuts);

        return new AnalyzeMerge(votes, !shut, analysis.SubstanceUnread);
    }

    // Every filtering row answers a percent against a declared threshold, so there is one comparison here.
    private static AnalyzeFilterVote Vote(
        string question,
        AnalyzeFinding finding,
        AnalyzeHeuristic? version,
        string unread)
    {
        // A row that did not run cannot vote to shut, so the gate stays open, and the line says why so it
        // cannot be mistaken for a gate the evidence opened.
        if (finding.DidNotRun)
            return new AnalyzeFilterVote(
                question,
                AnalyzeFinding.DidNotRunText,
                false,
                $"{AnalyzeFinding.DidNotRunText}: {finding.Why}");

        double score = Share(finding);

        // Without a version there is no threshold to compare with, so the gate stays open; the reason is
        // named so a failed read can be told from a heuristic with no live row.
        if (version is null)
            return new AnalyzeFilterVote(
                question,
                Percent(score),
                false,
                $"{Percent(score)} against no threshold: "
                    + $"no version of {AnalyzeHeuristics.For(question) ?? question} was read"
                    + (string.IsNullOrWhiteSpace(unread) ? string.Empty : $" ({unread})"));

        // AT OR BELOW SHUTS IT. The score is the share of the sentence that is worth answering, so a
        // low score is the case with nothing to look up.
        bool shuts = score <= version.Threshold;

        return new AnalyzeFilterVote(
            question,
            Percent(score),
            shuts,
            $"{Percent(score)} {(shuts ? "at or below" : "above")} {Percent(version.Threshold)}",
            version);
    }

    // A filtering row's finding is its score as a percent: the leading number of the cell, which also
    // shows the words behind it, or else the score column.
    public static double Share(AnalyzeFinding finding)
        => double.TryParse(
            finding.Finding.Split(':')[0].Trim().TrimEnd('%'),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double parsed)
            ? parsed
            : finding.Score;
}

// One filter row's contribution: what it found, whether it votes to shut the graph, the comparison
// that made it a vote, and the version its threshold came from.
public sealed record AnalyzeFilterVote(
    string Question,
    string Value,
    bool Shuts,
    string Against,
    AnalyzeHeuristic? Version = null);

// The merge as it ran, written as one line on the Analyze row and as a comment block atop the Enrich query, naming every version it read.
// SubstanceUnread is said only when no substance vote already said it did not run, so the reason appears once.
public sealed record AnalyzeMerge(
    IReadOnlyList<AnalyzeFilterVote> Votes,
    bool AsksTheGraph,
    string SubstanceUnread = "")
{
    public AnalyzeHeuristic? Substance => VersionFor(AnalyzeFilterMerge.Substance);

    public AnalyzeHeuristic? VersionFor(string question)
        => Votes
            .FirstOrDefault(vote => string.Equals(vote.Question, question, StringComparison.OrdinalIgnoreCase))
            ?.Version;

    public double? Threshold => Substance?.Threshold;

    public string Line
    {
        get
        {
            string inputs = Votes.Count == 0
                ? "no filter row answered"
                : string.Join(", ", Votes.Select(vote => $"{vote.Question} {vote.Against}"));

            string decision = $"merge: {inputs} -> {(AsksTheGraph ? "the graph is asked" : "the graph is not asked")}";

            var versions = Votes
                .Where(vote => vote.Version is not null)
                .Select(vote => vote.Version!.Version)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (versions.Count > 0)
                return $"{decision} | {(versions.Count == 1 ? "threshold" : "thresholds")} from {string.Join(", ", versions)}";

            bool alreadySaid = Votes.Any(vote =>
                string.Equals(vote.Question, AnalyzeFilterMerge.Substance, StringComparison.OrdinalIgnoreCase)
                && vote.Against.StartsWith(AnalyzeFinding.DidNotRunText, StringComparison.Ordinal));

            return string.IsNullOrWhiteSpace(SubstanceUnread) || alreadySaid
                ? decision
                : $"{decision} | substance did not run: {SubstanceUnread}";
        }
    }
}
