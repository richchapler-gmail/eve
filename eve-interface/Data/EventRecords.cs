using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// TranscriptCapture keeps prompt and response in typed columns for recall, with the rest in Payload so the schema can evolve.
// Feedback rows leave the exchange-specific columns null.
public sealed record TranscriptCapture(
    DateTimeOffset Timestamp,
    string ConversationId,
    string ExchangeId,
    string TurnId,
    string Role,
    JsonNode? Payload,
    string? Prompt = null,
    string? PackedPrompt = null,
    string? Response = null,
    string? PackerVersion = null);

// LogCapture carries the Logs columns by name, because Azure Data Explorer types each record by the Logs table's own columns.
// It stays separate from LogRecord because the sent JSON shape and the KQL ingest shape differ.
public sealed record LogCapture(
    string LogId,
    DateTimeOffset Timestamp,
    string Type,
    string Activity,
    string Outcome,
    string Level,
    string ConversationId,
    string ExchangeId,
    string Message,
    string Reason,
    long DurationMs,
    string Channel,
    string TranscriptId,
    string Source);

// CostCapture carries the Costs columns by name, one row per model call, typed by fnRouteCosts from the Costs table's own columns.
public sealed record CostCapture(
    DateTimeOffset Timestamp,
    string CallId,
    string Caller,
    string Channel,
    string Model,
    long InputTokens,
    long CacheWriteTokens,
    long CacheReadTokens,
    long OutputTokens,
    bool Measured,
    string TranscriptId,
    IReadOnlyList<string> TranscriptIds);

public static class TranscriptRoles
{
    // One row holding the prompt, what was sent, and the answer.
    public const string Exchange = "Exchange";

    public const string Feedback = "Feedback";
}

// Bump the packer version when the composed prompt format changes, not when retrieval happens to return different data.
// v5 is v4's one pipe-delimited line under bold headers, with the time the prompt was said headed "when" rather than "when, said".
public static class PromptPacker
{
    // v8 packed the recalled turns as one table and chunks as a Chunks block; v9 packs each memory under its place; v10 puts the question last;
    // v11 sets a prompt of several chunks out chunk by chunk, each with its own memories.
    // v12 packs at most Most Packed under each chunk, where v11 shared the places among them all, and only what stands out for that chunk; v13 packs nothing under a chunk that names nothing;
    // v14 packs up to three times Most Packed for a chunk that asks for a count, an order or a list; v15 packs Most Packed for every chunk again.
    public const string Version = "v15";
}

// TurnConfigurationCapture carries every TurnConfigurations column by name, the retired seats as "": decision-schema-changes-may-only-append.
public sealed record TurnConfigurationCapture(
    DateTimeOffset Timestamp,
    string TranscriptId,
    string Channel,
    string Baseline,
    string EnrichModel,
    string EnrichSource,
    string SubmitModel,
    string SubmitSource,
    string RefineModel,
    string RefineSource,
    string Known,
    string KnownFrom,
    string IdentifyModel,
    string IdentifySource,
    string SelectModel,
    string SelectSource,
    string JudgeModel,
    string JudgeSource,
    string RepackModel,
    string RepackSource,
    int AnswerSentenceLimit,
    string LearnModel,
    string LearnSource,
    string Thinking);

// JudgmentCapture carries the Judgments columns by name; a score the judge did not give is null, as the table holds it.
public sealed record JudgmentCapture(
    DateTimeOffset JudgedAt,
    string TrialId,
    int StepNumber,
    int Attempt,
    int QuestionStepNumber,
    string QuestionId,
    string QuestionType,
    bool IsAbstention,
    bool? Verdict,
    int? Score,
    int? Accuracy,
    int? Depth,
    int? Groundedness,
    int? Concision,
    JsonNode? Reasons,
    string JudgeModel,
    string RubricVersion,
    decimal? CostUsd,
    JsonNode? Tokens,
    string Error,
    string BenchmarkJudge,
    bool? StrictVerdict);

// ReportCapture is one part of one report, as the Reports table holds it.
public sealed record ReportCapture(
    string ReportId,
    string Level,
    string EvaluationId,
    string RunId,
    int FormVersion,
    DateTimeOffset WrittenAt,
    string WrittenBy,
    string EveBuild,
    int Part,
    int Parts,
    string ReportJsonPart);
