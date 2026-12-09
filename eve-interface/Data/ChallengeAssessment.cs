using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace maas.Data;

// A run's challenge as kept, the instruction, prompt and reply exactly as sent and received, so the decision it led to can be checked and the ask
// repeated; Verdicts hold the Devil's Advocate's verdict on the question it picked, and older challenges have none.
public sealed record ChallengeRecord(string Headline, string Fix, string Model, IReadOnlyList<string> Evidence, string Instruction, string Prompt, string Reply,
    IReadOnlyList<DevilsAdvocateVerdict>? Verdicts = null);

// What a run's lowest answers share, said as one thing to go fix, from one call on the run's Judge model; a working aid kept out of the
// results report, the owner: "this is not a judgment we'll share in the dissertation, this is just to help us figure out what to work on
// next".
public static class ChallengeAssessment
{
    public const string Caller = "challenge";

    // Kept in Reports under this Level, apart from the run and evaluation reports the dissertation draws on, so a run's challenge is asked once.
    public const string Level = "challenge";

    public static string Json(ChallengeRecord record) => System.Text.Json.JsonSerializer.Serialize(record);

    public static ChallengeRecord? Read(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : System.Text.Json.JsonSerializer.Deserialize<ChallengeRecord>(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
    // Room for the three lines and the chain with thinking off; with thinking on, 400 went to thinking and the reply came back empty.
    public const int MaxTokens = 1600;

    // What Eve was given is cut to this many characters an answer, so five answers stay one bounded call; the prompt says so.
    public const int GivenLength = 6000;

    public const string NotYet = "Not assessed yet. Find the challenge asks the judge what the five lowest answers have in common.";
    public const string NotYetShort = "not assessed yet";

    // How Eve answers, by the names of the stages that do it, so a fix can name the stage to check. Kept beside the instruction, so a change to a
    // stage changes it.
    public const string Architecture =
        "How Eve answers, stage by stage, by the names to check. Transcribe records each turn in the Transcripts table with its embedding. " +
        "As a turn lands, an update policy parses it (fnParse) and writes each noun it mentions into the Nodes table and each verb between " +
        "two nouns into the Edges table, the graph recall reads. " +
        "Enrich recalls for a new prompt: it finds the prompt's nouns, ranks past turns whose graph shares them by how many they share, each noun counting 1 when the user said it and " +
        "the Heuristics row recallEveWeight when only Eve did, and then newest first, adds turns close in meaning by vector similarity at or above the Heuristics row recallSimilarity, and packs at most " +
        "recallPackedTurns turns, five by default, cutting the rest. fnGenerate sends what Enrich packed, with the Instructions, to the model, " +
        "which answers. The judge scores the answer against the expected one. In a trial, each question's history is loaded into memory and " +
        "the question asked after the evaluation's pause. ";

    // The chain is a lead, not a verdict.
    public const string Instruction =
        Architecture +
        "You investigate the five lowest-scoring answers of one run of Eve, a memory system under test. Each comes with its question, the expected " +
        "answer, Eve's answer, the judge's reasons, what Eve was given to answer from, and a chain of evidence that follows the expected answer " +
        "through the history, the transcript, the graph, what recall packed and the answer, each link marked held, broken or unchecked. " +
        "The transcript and graph links compare when each row landed with when the question was asked: a row that landed only after the question " +
        "is a timing problem, memory arriving too late for recall, not a missing fact. An unchecked link was not tested and is not a break. " +
        "The first broken link is a lead, not a verdict: check it against the rest, and look past the chain too, at anything it does not test, " +
        "such as dates and the order of sessions, a later fact superseding an earlier one, a question that is ambiguous, an expected answer that is " +
        "wrong, or a judge that misread the answer. Find the one problem worth fixing first, then choose the one question that shows it best; " +
        "the challenge, the problem and the fix are about that question alone, not the others, and say what goes wrong in the system with that " +
        "question's own facts as the example. " +
        "Write for someone seeing this for the first time: short plain sentences, no jargon, no names of people, no quotes from the chain. " +
        "Reply in these lines and nothing else. " +
        "\"Challenge: \" then five to twelve everyday words saying what went wrong with that question's own facts, as an example someone could " +
        "picture, such as \"Eve said the mountain bike when it was the road bike\". " +
        "\"Problem: \" then one or two short everyday sentences on that one question: what the person had said, what Eve was handed when asked, " +
        "and what she answered, with the actual facts, no stage, table or setting names. " +
        "\"Fix: \" then one or two sentences that are the whole fix, complete in themselves: the stage to change, what to change there, and how " +
        "the next run would show it worked. " +
        "\"Evidence: \" then the label of the one question that best shows the problem. " +
        "\"Chain:\" on a line of its own, then one line per stage of that question, from where the answer was said to the answer given: ✓ for " +
        "held, ✗ for broken or ? for not known, then the stage in two or three words, a colon, and at most twelve words on what you found. Use " +
        "the traced stages, correct any the trace got wrong, and add a stage of your own where the problem lies outside them.";

    // The challenge as Markdown to paste: the run, the judge's headline and fix, every question it read, and the evidence question with its chain.
    public static string ShareText(string runId, string evaluation, ChallengeRecord record, string evidenceLine, string chain)
    {
        ArgumentNullException.ThrowIfNull(record);
        var text = new StringBuilder();
        text.Append("# Challenge · ").Append(evaluation).Append(" · ").AppendLine(runId);
        text.AppendLine();
        if (record.Headline.Length > 0)
            text.Append("**").Append(record.Headline).AppendLine("**").AppendLine();
        if (Plain(record.Reply) is { Length: > 0 } plain)
            text.AppendLine(plain).AppendLine();
        text.AppendLine(record.Fix).AppendLine();
        text.Append("Read by ").Append(record.Model).Append(" from ").AppendLine(string.Join(", ", record.Evidence)).AppendLine();
        text.AppendLine(evidenceLine).AppendLine();
        text.AppendLine("Chain of evidence:");
        text.AppendLine(chain);
        return text.ToString();
    }

    // The five answers as the judge reads them, each under its label with its chain of evidence.
    public static string BuildPrompt(IReadOnlyList<QuestionResult> lowest, IReadOnlyList<IReadOnlyList<ChainLink>> chains)
    {
        ArgumentNullException.ThrowIfNull(lowest);
        ArgumentNullException.ThrowIfNull(chains);
        var text = new StringBuilder();
        for (int index = 0; index < lowest.Count; index++)
        {
            var result = lowest[index];
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{result.Label} · {result.Memory} · {result.QuestionType} · score {result.Score:0.0} of 10 · the benchmark's judge passed {result.Passed} of {result.Judged}"));
            text.Append("Question: ").AppendLine(result.Prompt);
            text.Append("Expected answer: ").AppendLine(result.ExpectedAnswer);
            text.Append("Eve's answer, its lowest-scoring pass: ").AppendLine(result.Response);
            text.Append("The judge: ").AppendLine(result.Judgment.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal));
            string given = result.Given.Length > GivenLength
                ? result.Given[..GivenLength] + string.Create(CultureInfo.InvariantCulture, $" [the first {GivenLength:N0} of {result.Given.Length:N0} characters]")
                : result.Given;
            text.Append("What Eve was given: ").AppendLine(given.Length > 0 ? given : "(nothing recorded)");
            if (index < chains.Count)
                text.AppendLine("Chain of evidence:").AppendLine(EvidenceChain.Lines(chains[index]));
            text.AppendLine();
        }
        return text.ToString();
    }

    // The headline and the rest read back up to the evidence line; a reply in any other shape keeps its whole text as the fix and has no headline.
    public static (string Headline, string Fix) Parse(string? reply)
    {
        string text = (reply ?? string.Empty).Trim();
        var headline = Regex.Match(text, @"^\s*\**Challenge\**\s*:\s*(?<line>.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        // A reply with a Problem line keeps Problem, Fix and Also with their labels, one to a line; an older reply keeps what follows Fix.
        var fix = Regex.Match(text, @"^\s*\**Problem\**\s*:", RegexOptions.Multiline | RegexOptions.IgnoreCase).Success
            ? Regex.Match(text, @"^(?<line>\s*\**Problem\**\s*:[\s\S]+?)\s*(?=^\s*\**Evidence\**\s*:|\z)", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            : Regex.Match(text, @"^\s*\**Fix\**\s*:\s*(?<line>[\s\S]+?)\s*(?=^\s*\**Evidence\**\s*:|\z)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return headline.Success && fix.Success
            ? (headline.Groups["line"].Value.Trim(), Regex.Replace(fix.Groups["line"].Value.Trim(), @"\n\s*\n", "\n").Replace("**", string.Empty, StringComparison.Ordinal))
            : (string.Empty, text);
    }

    // A kept Fix's labelled lines, Problem and Fix; Also is left off, and an older unlabelled reply is its own Fix. Worst Response's box and the
    // Responses page both read them.
    public static (string? Problem, string? Fix) ProblemAndFix(string? fix)
    {
        string? problem = null, repair = null;
        var plain = new List<string>();
        foreach (string reason in (fix ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var labelled = Regex.Match(reason, @"^(?<label>Problem|Fix|Also)\s*:\s*(?<text>.*)$");
            if (!labelled.Success)
                plain.Add(reason);
            else if (labelled.Groups["label"].Value == "Problem")
                problem = labelled.Groups["text"].Value;
            else if (labelled.Groups["label"].Value == "Fix")
                repair = labelled.Groups["text"].Value;
        }
        if (problem is null && repair is null && plain.Count > 0)
            repair = string.Join(" ", plain);
        return (problem, repair);
    }

    // The judge's explanation in everyday words; empty for a challenge kept before it was asked for, until it is asked again.
    public static string Plain(string? reply)
    {
        var plain = Regex.Match((reply ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal),
            @"^\s*\**Plain\**\s*:\s*(?<text>[\s\S]+?)\s*(?=^\s*\**(?:Problem|Fix|Also|Evidence|Chain)\**\s*:|\z)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        return plain.Success ? Regex.Replace(plain.Groups["text"].Value.Trim(), @"\s*\n\s*", " ").Replace("**", string.Empty, StringComparison.Ordinal) : string.Empty;
    }

    // The question the judge chose to show the challenge and its chain as the judge wrote it; an empty label and no links when the reply has none,
    // as a challenge kept before the judge wrote its own chain.
    public static (string Label, IReadOnlyList<ChainLink> Links) Chain(string? reply)
    {
        string text = (reply ?? string.Empty).Replace("\r", string.Empty, StringComparison.Ordinal);
        var label = Regex.Match(text, @"^\s*\**Evidence\**\s*:\s*(?<label>\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var start = Regex.Match(text, @"^\s*\**Chain\**\s*:\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (!start.Success)
            return (label.Success ? label.Groups["label"].Value.Trim('*', '.', ',') : string.Empty, []);
        var links = new List<ChainLink>();
        foreach (string line in text[(start.Index + start.Length)..].Split('\n'))
        {
            var link = Regex.Match(line, @"^\s*[-*]?\s*(?<mark>[✓✗?])\s*\**(?<stage>[^:*]+?)\**\s*:\s*(?<detail>.+)$");
            if (link.Success)
                links.Add(new ChainLink(link.Groups["stage"].Value.Trim(), link.Groups["mark"].Value switch { "✓" => true, "✗" => false, _ => null }, link.Groups["detail"].Value.Trim()));
        }
        return (label.Success ? label.Groups["label"].Value.Trim('*', '.', ',') : string.Empty, links);
    }
}
