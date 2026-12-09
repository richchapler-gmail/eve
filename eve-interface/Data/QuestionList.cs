using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace maas.Data;

// The Questions page's list: one set's loaded questions, its contested ones shown or not, narrowed by a searched word, and the line that counts them.
public static class QuestionList
{
    // A line of the set dropdown: a benchmark's heading, which is not chosen, or one of its sets with how many of its questions are imported. A set
    // with any question imported can be chosen; one partly imported says how far, so it reads as partly ready.
    public sealed record SetChoice(string Text, string? FlavorId, int Imported = 0, int Published = 0)
    {
        public bool IsHeading => FlavorId is null;
        public bool Loaded => Imported > 0;
        public string Label => Imported <= 0 ? $"{Text} (none imported)"
            : Published > Imported ? $"{Text} ({Imported.ToString("N0", CultureInfo.InvariantCulture)} of {Published.ToString("N0", CultureInfo.InvariantCulture)} questions imported)"
            : Text;
    }

    // Every set under its benchmark's name, each by its whole title, a set not yet loaded into Data Explorer marked so it is drawn as a ghost
    // that cannot be chosen; a benchmark that is one set is that set alone, with no heading.
    public static IReadOnlyList<SetChoice> Choices(IReadOnlyList<LongMemEvalFlavor> flavors, IReadOnlyDictionary<string, int> imported)
    {
        var choices = new List<SetChoice>();
        foreach (var benchmark in flavors.GroupBy(flavor => flavor.Benchmark))
        {
            if (benchmark.Count() > 1)
                choices.Add(new SetChoice(benchmark.Key, null));
            choices.AddRange(benchmark.Select(flavor => new SetChoice(flavor.Title, flavor.Id, imported.TryGetValue(flavor.Id, out int count) ? count : 0, flavor.PublishedQuestions)));
        }
        return choices;
    }

    // Most a page draws at once; a search or a narrower show reaches the rest.
    public const int MostDrawn = 200;

    public static bool IsContested(string questionId, IReadOnlyDictionary<string, ContestStanding> standings)
        => standings.TryGetValue(questionId, out var standing) && standing.Contested;

    // The uncontested and the contested each shown or left out, as their boxes say, and a searched word looked for in the question, its expected
    // answer and its id, case aside.
    public static IReadOnlyList<LongMemEvalQuestion> Shown(IEnumerable<LongMemEvalQuestion> questions, IReadOnlyDictionary<string, ContestStanding> standings,
        bool uncontested, bool contested, string? word)
        => (questions ?? []).Where(question => IsContested(question.QuestionId, standings) ? contested : uncontested)
            .Where(question => string.IsNullOrWhiteSpace(word)
                || HistorySearch.Holds(question.Question, word) || HistorySearch.Holds(question.Answer, word) || HistorySearch.Holds(question.QuestionId, word))
            .ToArray();

    // "1,540 questions · 99 contested · 1,441 in play", then how many of them are shown when that is fewer.
    public static string CountLine(int total, int contested, int shown)
    {
        string line = string.Create(CultureInfo.InvariantCulture, $"{total:N0} questions · {contested:N0} contested · {total - contested:N0} in play");
        int drawn = Math.Min(shown, MostDrawn);
        return drawn == total ? line
            : shown > MostDrawn ? line + string.Create(CultureInfo.InvariantCulture, $" · showing the first {MostDrawn:N0} of {shown:N0}; search to narrow")
            : line + string.Create(CultureInfo.InvariantCulture, $" · showing {shown:N0}");
    }
}
