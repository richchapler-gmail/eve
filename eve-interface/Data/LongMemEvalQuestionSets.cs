using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace maas.Data;

// One LongMemEval question as a question set sees it: its id and the stratum it is dealt from.
public sealed record LongMemEvalQuestionKey(string QuestionId, string QuestionType, bool IsAbstention)
{
    public string Stratum => LongMemEvalQuestionSets.StratumOf(QuestionType, IsAbstention);
}

// One stratum's count in the benchmark and in each set, for the Questions page.
public sealed record LongMemEvalStratumBreakdown(string Stratum, int Benchmark, double Share, IReadOnlyList<int> PerSet)
{
    // The stratum's remainder, in no set, so every set holds the same count of it.
    public int LeftOut => Benchmark - PerSet.Sum();
}

// The ten frozen question sets: every question in exactly one, each set mirroring the benchmark's mix of types.
// eve-documentation/DECISIONS.md#decision-question-sets-v1-are-ten-stratified-frozen-sets
public static class LongMemEvalQuestionSets
{
    // v1 shuffles by the SHA-256 of the question id; a later version, saved in QuestionSetVersions, mixes its own name in, so it is a new shuffle
    // that is the same on every read. An evaluation keeps the ids it drew, so a new version never moves the questions under it.
    public const string Version = "v1";
    public const int Count = 10;

    // "v4" after v1, v2 and v3: the next version a regenerate saves.
    public static string NextVersion(IEnumerable<string> versions)
        => "v" + (versions.Select(Number).DefaultIfEmpty(1).Max() + 1).ToString(CultureInfo.InvariantCulture);

    // The versions newest first, v1 always among them because it is the rule and not a row.
    public static IReadOnlyList<string> Ordered(IEnumerable<string> saved)
        => saved.Append(Version).Where(version => Number(version) > 0).Distinct(StringComparer.Ordinal).OrderByDescending(Number).ToArray();

    private static int Number(string version)
        => version.Length > 1 && version[0] == 'v' && int.TryParse(version[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;

    // Abstention is its own stratum, because the benchmark marks it on the id across every type, and a random deal could leave a set without any.
    public static string StratumOf(string questionType, bool isAbstention)
        => isAbstention ? LongMemEvalPublication.AbstentionFilter : questionType;

    // The benchmark's types in its own order, then abstention, then anything the benchmark adds later.
    public static IReadOnlyList<string> StrataIn(IEnumerable<LongMemEvalQuestionKey> questions)
    {
        var present = questions.Select(question => question.Stratum).Distinct(StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var known = LongMemEvalPublication.QuestionTypes.Append(LongMemEvalPublication.AbstentionFilter).ToList();
        return known.Where(present.Contains)
            .Concat(present.Where(stratum => !known.Contains(stratum)).OrderBy(stratum => stratum, StringComparer.Ordinal))
            .ToArray();
    }

    // Each stratum in a fixed shuffle, the SHA-256 of the question id, dealt one question per set in turn; the remainder that would make one set
    // hold more of a type than another is left out, so every set holds exactly the same count of every stratum.
    public static IReadOnlyDictionary<string, int> Assign(IEnumerable<LongMemEvalQuestionKey> questions, string version = Version)
    {
        var distinct = questions
            .Where(question => question.QuestionId.Length > 0)
            .GroupBy(question => question.QuestionId, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();

        var assigned = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string stratum in StrataIn(distinct))
        {
            var shuffled = distinct.Where(question => question.Stratum == stratum).OrderBy(question => Shuffle(version, question.QuestionId), StringComparer.Ordinal).ToArray();
            int dealt = shuffled.Length / Count * Count;
            for (int index = 0; index < dealt; index++)
                assigned[shuffled[index].QuestionId] = index % Count + 1;
        }

        return assigned;
    }

    public static IReadOnlyList<string> IdsOf(int set, IReadOnlyDictionary<string, int> assigned)
        => assigned.Where(entry => entry.Value == set).Select(entry => entry.Key).OrderBy(id => id, StringComparer.Ordinal).ToArray();

    public static IReadOnlyList<LongMemEvalStratumBreakdown> Breakdown(IReadOnlyList<LongMemEvalQuestionKey> questions, string version = Version)
    {
        var assigned = Assign(questions, version);
        var distinct = questions.Where(question => question.QuestionId.Length > 0).GroupBy(question => question.QuestionId, StringComparer.Ordinal).Select(group => group.First()).ToArray();
        int total = distinct.Length;

        return StrataIn(distinct).Select(stratum =>
        {
            var inStratum = distinct.Where(question => question.Stratum == stratum).ToArray();
            var perSet = Enumerable.Range(1, Count).Select(set => inStratum.Count(question => assigned.TryGetValue(question.QuestionId, out int dealt) && dealt == set)).ToArray();
            return new LongMemEvalStratumBreakdown(stratum, inStratum.Length, total == 0 ? 0 : inStratum.Length / (double)total, perSet);
        }).ToArray();
    }

    // "multi-session · 121 · 24.2% of the benchmark · per set 12 12 12 12 12 12 12 12 12 12 · 1 left over"
    public static string BreakdownLine(LongMemEvalStratumBreakdown row)
        => $"{row.Stratum} · {row.Benchmark.ToString(CultureInfo.InvariantCulture)} · {(row.Share * 100).ToString("0.0", CultureInfo.InvariantCulture)}% of the benchmark · per set {string.Join(" ", row.PerSet.Select(count => count.ToString(CultureInfo.InvariantCulture)))} · {row.LeftOut.ToString(CultureInfo.InvariantCulture)} left over";

    // "Question sets v1: 10 sets of 48, the same count of every type in each; 20 of the 500 questions are left over"
    public static string TotalLine(IReadOnlyList<LongMemEvalStratumBreakdown> rows, string version = Version)
    {
        int perSet = rows.Sum(row => row.PerSet.FirstOrDefault());
        int leftOut = rows.Sum(row => row.LeftOut);
        return $"Question sets {version}: {Count.ToString(CultureInfo.InvariantCulture)} sets of {perSet.ToString(CultureInfo.InvariantCulture)}, the same count of every type in each; "
            + $"{leftOut.ToString(CultureInfo.InvariantCulture)} of the {rows.Sum(row => row.Benchmark).ToString(CultureInfo.InvariantCulture)} questions are left over";
    }

    // "Set 3 · 48 questions · single-session-user 6 · single-session-assistant 6 · … · abstention 3"
    public static string SetLine(int set, IReadOnlyList<LongMemEvalStratumBreakdown> rows)
        => $"Set {set.ToString(CultureInfo.InvariantCulture)} · {rows.Sum(row => row.PerSet[set - 1]).ToString(CultureInfo.InvariantCulture)} questions · "
            + string.Join(" · ", rows.Select(row => $"{row.Stratum} {row.PerSet[set - 1].ToString(CultureInfo.InvariantCulture)}"));

    // v1 hashes the id alone, as it always has; any later version mixes its name in, so it deals a different, equally balanced split.
    private static string Shuffle(string version, string questionId)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version == Version ? questionId : version + ":" + questionId)));
}

// The question set versions made after v1, one row each, never updated: a version is only its name, which decides its shuffle.
// eve-documentation/DECISIONS.md#decision-question-sets-v1-are-ten-stratified-frozen-sets
public static class QuestionSetVersionTable
{
    // Made on the first regenerate, as the LongMemEval tables are made on the first import, so reading before then finds only v1.
    public static string CreateCommand { get; } =
        $".create-merge table {EveTables.QuestionSetVersions} (Version: string, CreatedAt: datetime, CreatedBy: string)";

    // Fuzzy, so before the first New version, when the table does not exist yet, the read answers v1 alone instead of failing.
    public static string Query { get; } = $"union isfuzzy=true {EveTables.QuestionSetVersions}, (print Version = \"{LongMemEvalQuestionSets.Version}\") | distinct Version";

    public static string AppendCommand(string version, DateTimeOffset createdAt, string createdBy)
        => $@".set-or-append {EveTables.QuestionSetVersions} <|
datatable(Version: string, CreatedAt: datetime, CreatedBy: string)
[
    {KustoText.Quote(version)}, datetime({createdAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)}), {KustoText.Quote(createdBy)}
]";

    public static IReadOnlyList<string> Read(IReadOnlyList<KustoRow> rows)
        => LongMemEvalQuestionSets.Ordered(rows.Select(row => row.Text("Version") ?? string.Empty));
}
