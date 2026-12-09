using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace maas.Data;

// LoCoMo's answer-key audit, read from one fixed commit so the same rows come back every time, and turned into contests that set its
// questionable questions aside. eve-documentation/DECISIONS.md#decision-a-contest-sets-a-questionable-question-aside
public static class LoCoMoAudit
{
    public const string Commit = "9493fb4b4af4256ed17a18e8fd0b3cfdeec29539";

    // The audit's files are numbered in the order locomo10.json holds its conversations; checked 2026-11-17 by matching every audited question's text.
    public static IReadOnlyList<string> SampleIds { get; } = ["conv-26", "conv-30", "conv-41", "conv-42", "conv-43", "conv-44", "conv-47", "conv-48", "conv-49", "conv-50"];

    public static string FileUrl(int conversation)
        => string.Create(CultureInfo.InvariantCulture, $"https://raw.githubusercontent.com/dial481/locomo-audit/{Commit}/audit/errors_conv_{conversation}.json");

    // Its citation-only findings keep a right answer pointing at the wrong turn, which scores nothing wrong, so they set nothing aside; the 99 others do.
    public const string CitationOnly = "WRONG_CITATION";

    public const string ContestedBy = "Penfield Labs LoCoMo audit (dial481/locomo-audit)";

    public const string Reference =
        "Penfield Labs. (2026). LoCoMo benchmark audit [Data set; independent, not peer reviewed]. GitHub. https://github.com/dial481/locomo-audit " +
        "Alongside: Northcutt, C. G., Athalye, A., & Mueller, J. (2021). Pervasive label errors in test sets destabilize machine learning benchmarks. " +
        "In Proceedings of the Neural Information Processing Systems Track on Datasets and Benchmarks. https://arxiv.org/abs/2103.14749";

    // The reason LoCoMo's import gave when it withdrew the audit's contests on 2026-11-14; a withdrawal for any other reason was someone's own, and stands.
    public const string ImportWithdrawalReason = "Withdrawn: the audit that contested it is not a published paper.";

    // Why Purge on Benchmarks withdrew the audit's contests; Import files them again, as it does the import's own withdrawals.
    public const string PurgeReason = "Withdrawn: its source's contests were purged on Benchmarks.";

    // Where Download keeps the ten files in the benchmarks folder, named for the commit they came from.
    public static string FolderName => $"locomo-audit-{Commit[..7]}";

    public static string FileName(int conversation) => string.Create(CultureInfo.InvariantCulture, $"errors_conv_{conversation}.json");

    public sealed record Finding(string QuestionId, string ErrorType, string Reasoning);

    // One file's findings with Eve's question ids: the audit's locomo_N_qaK counts K from 0, and Eve's {sample}_q{K+1}, three digits.
    public static IReadOnlyList<Finding> Read(int conversation, string json)
    {
        string sample = SampleIds[conversation];
        var findings = new List<Finding>();
        using var document = JsonDocument.Parse(json);
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            string id = entry.TryGetProperty("question_id", out var raw) ? raw.GetString() ?? string.Empty : string.Empty;
            int at = id.LastIndexOf("_qa", StringComparison.Ordinal);
            if (at < 0 || !int.TryParse(id[(at + 3)..], NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                continue;
            string type = entry.TryGetProperty("error_type", out var kind) ? kind.GetString() ?? string.Empty : string.Empty;
            string reasoning = entry.TryGetProperty("reasoning", out var why) ? why.GetString() ?? string.Empty : string.Empty;
            findings.Add(new Finding(string.Create(CultureInfo.InvariantCulture, $"{sample}_q{index + 1:000}"), type, reasoning));
        }
        return findings;
    }

    // The findings still to file: never a citation-only one, never one already contested, and never one someone withdrew themselves.
    public static IReadOnlyList<Finding> ToFile(IEnumerable<Finding> findings, IReadOnlyDictionary<string, ContestStanding> standings)
        => findings
            .Where(finding => finding.ErrorType != CitationOnly)
            .Where(finding => !standings.TryGetValue(finding.QuestionId, out var standing)
                || (!standing.Contested && standing.Because is ImportWithdrawalReason or PurgeReason))
            .GroupBy(finding => finding.QuestionId, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();

    public static string Because(Finding finding) => $"{finding.ErrorType}: {finding.Reasoning}";

    // How many of the audit's contests stand now.
    public static int Standing(IReadOnlyDictionary<string, ContestStanding> standings)
        => standings.Values.Count(standing => standing.Contested && standing.By == ContestedBy);

    // A withdrawal for each of the audit's contests still standing, so Purge takes the source's contests back out of the table's standing.
    public static IReadOnlyList<ContestStanding> Withdrawals(IReadOnlyDictionary<string, ContestStanding> standings, string by, DateTimeOffset at)
        => standings.Values.Where(standing => standing.Contested && standing.By == ContestedBy)
            .Select(standing => standing with { Contested = false, By = by, Because = PurgeReason, At = at })
            .ToArray();
}
