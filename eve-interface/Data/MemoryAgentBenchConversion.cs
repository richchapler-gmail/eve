using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One MemoryAgentBench row as its parquet file holds it: a long document, its questions, each question's acceptable answers, and its source.
public sealed record MemoryAgentBenchRow(string Context, IReadOnlyList<string> Questions, IReadOnlyList<IReadOnlyList<string>> Answers, string Source);

// MemoryAgentBench's rows rewritten as LongMemEval instances, each chunk a session a minute after the last, so a later fact is later in time.
// eve-documentation/DECISIONS.md#decision-memoryagentbench-is-fed-in-chunks-of-about-4000-tokens
public static class MemoryAgentBenchConversion
{
    public const string Benchmark = "MemoryAgentBench";

    // About 4,000 tokens at about four characters a token, the paper's usual chunk; the owner left the size to Eve on
    // 2026-11-14.
    public const int ChunkCharacters = 16_000;

    // A chunk is cut no sooner than half way, so a document with few breaks still makes chunks near the size.
    private const int ShortestCut = ChunkCharacters / 2;

    public const string Acknowledgement = "Noted.";

    // Each part, a card of its own on Benchmarks, by its set id: its split's name in the dataset and the category its questions are given.
    public static IReadOnlyDictionary<string, (string Split, string QuestionType)> Parts { get; } = new Dictionary<string, (string, string)>
    {
        ["mab-cr"] = ("Conflict_Resolution", "conflict-resolution"),
        ["mab-ar"] = ("Accurate_Retrieval", "accurate-retrieval"),
        ["mab-ttl"] = ("Test_Time_Learning", "test-time-learning"),
        ["mab-lru"] = ("Long_Range_Understanding", "long-range-understanding")
    };

    public static string FileName(string split) => $"{split}-00000-of-00001.parquet";

    public static string FileUrl(string split) => $"https://huggingface.co/datasets/ai-hyz/MemoryAgentBench/resolve/main/data/{FileName(split)}";

    // Each chunk a minute after the last from one fixed start, so every load dates the same document the same way.
    private static readonly DateTime FirstChunkAt = new(2025, 1, 1, 9, 0, 0, DateTimeKind.Unspecified);

    // Rows whose source is LongMemEval itself, which Accurate Retrieval carries again; LongMemEval is loaded as itself.
    public static bool IsLongMemEvalCopy(string source) => source.StartsWith("longmemeval", StringComparison.OrdinalIgnoreCase);

    public static int QuestionCount(IEnumerable<MemoryAgentBenchRow> rows)
        => (rows ?? []).Where(row => !IsLongMemEvalCopy(row.Source)).Sum(row => Math.Min(row.Questions.Count, row.Answers.Count));

    // The document cut at the last paragraph break before the size, else the last line break, else the last sentence's end, else at the size.
    public static IReadOnlyList<string> Chunks(string context)
    {
        string text = (context ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        var chunks = new List<string>();
        int start = 0;
        while (start < text.Length)
        {
            int remaining = text.Length - start;
            if (remaining <= ChunkCharacters)
            {
                chunks.Add(text[start..].Trim());
                break;
            }
            int cut = Cut(text, start);
            chunks.Add(text[start..cut].Trim());
            start = cut;
        }
        return chunks.Where(chunk => chunk.Length > 0).ToArray();
    }

    private static int Cut(string text, int start)
    {
        int end = start + ChunkCharacters;
        foreach (string mark in new[] { "\n\n", "\n", ". " })
        {
            int at = text.LastIndexOf(mark, end - 1, ChunkCharacters - ShortestCut, StringComparison.Ordinal);
            if (at >= start + ShortestCut)
                return at + mark.Length;
        }
        return end;
    }

    // One instance per question; every question of a row carries the row's whole document as its history, and the question is asked a minute
    // after the last chunk. An id is the source, the row's place in the file and the question's place in the row, so it is the same every load.
    public static IEnumerable<JsonObject> Instances(IReadOnlyList<MemoryAgentBenchRow> rows, string questionType)
        => (rows ?? []).SelectMany((row, index) => Instances(row, index, questionType));

    // One row's questions, index its place in the file from zero, so a part is rewritten a row at a time and only one document is held;
    // each part of the document is written once and shared by every question's history.
    public static IEnumerable<JsonObject> Instances(MemoryAgentBenchRow row, int index, string questionType)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (IsLongMemEvalCopy(row.Source))
            yield break;
        string rowKey = $"{row.Source}_r{(index + 1).ToString("000", CultureInfo.InvariantCulture)}";
        var chunks = Chunks(row.Context);
        var told = chunks.Select((chunk, at) => $"Please remember this, part {at + 1} of {chunks.Count}:\n\n{chunk}").ToArray();
        var ids = chunks.Select((_, at) => $"{rowKey}_c{(at + 1).ToString("000", CultureInfo.InvariantCulture)}").ToArray();
        var dates = chunks.Select((_, at) => Date(at)).ToArray();
        int count = Math.Min(row.Questions.Count, row.Answers.Count);
        for (int question = 0; question < count; question++)
        {
            yield return new JsonObject
            {
                ["question_id"] = $"{rowKey}_q{(question + 1).ToString("000", CultureInfo.InvariantCulture)}",
                ["question_type"] = questionType,
                ["question"] = row.Questions[question],
                ["answer"] = Answer(row.Answers[question]),
                ["question_date"] = Date(chunks.Count),
                ["haystack_session_ids"] = new JsonArray(ids.Select(id => (JsonNode?)id).ToArray()),
                ["haystack_dates"] = new JsonArray(dates.Select(date => (JsonNode?)date).ToArray()),
                ["haystack_sessions"] = new JsonArray(told.Select(content => (JsonNode?)new JsonArray(
                    new JsonObject { ["role"] = "user", ["content"] = content, ["has_answer"] = false },
                    new JsonObject { ["role"] = "assistant", ["content"] = Acknowledgement, ["has_answer"] = false })).ToArray()),
                ["answer_session_ids"] = new JsonArray()
            };
        }
    }

    // Several acceptable answers are all named, so the judge accepts any of them.
    public static string Answer(IReadOnlyList<string> answers)
    {
        var distinct = (answers ?? []).Select(answer => answer.Trim()).Where(answer => answer.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        return distinct.Length <= 1 ? distinct.FirstOrDefault() ?? string.Empty : "Any of: " + string.Join(" | ", distinct);
    }

    private static string Date(int chunk) => FirstChunkAt.AddMinutes(chunk).ToString(LongMemEvalHistory.DateFormat, CultureInfo.InvariantCulture);
}
