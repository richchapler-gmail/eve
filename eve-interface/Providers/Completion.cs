using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;

namespace maas.Providers;

// What a turn's caller reads of it: one Submit, its answer and what it cost.

// The four token counts the ledger records.
public sealed record CompletionTokens(int Input, int CacheWrite, int CacheRead, int Output)
{
    public static readonly CompletionTokens Empty = new(0, 0, 0, 0);

    public int Total => Input + CacheWrite + CacheRead + Output;
}

// A dollar figure, or an honest refusal to give one.
public sealed record CompletionCost(bool Priced, double? Usd, string Reason = "")
{
    public static readonly CompletionCost Unpriced = new(false, null, "no cost came back");

    public string Display => Priced && Usd is double usd ? usd.ToString("C4") : "unpriced";
}

// One model call inside Submit: which step spent it, on which model, and what it cost.
public sealed record CompletionCall(
    string Step,
    string Model,
    string Function,
    CompletionTokens Tokens,
    CompletionCost Cost,
    int Milliseconds);

// What the turn's one Submit sent and got back, with the model calls it made and what they cost.
public sealed record CompletionSubmit(
    string Prompt,
    string PromptSource,
    string Response,
    IReadOnlyList<CompletionCall> Calls,
    CompletionTokens Tokens,
    CompletionCost Cost,
    int Milliseconds);

// One answered turn: Submit's answer and why it stopped.
public sealed record Completion(
    string Response,
    string StopReason,
    string StopStep,
    string StopDetail,
    string Model,
    string PersonPrompt,
    string EnrichedPrompt,
    CompletionSubmit Submit,
    CompletionTokens Tokens,
    CompletionCost Cost,
    int TotalMs,
    string InstructionSha256,
    TimeSpan RoundTrip)
{
    // The last shared point before the channels diverge, so the display rule is applied once; Response is the model's bytes and ResponseForDisplay is what a person reads.
    // Derived rather than cached, because a record supports `with` and a cached field would go stale.
    public string ResponseForDisplay => MarkdownPlainText.Strip(Response);

    // How many times Submit had to be called to get this answer. One unless the first connection never
    // carried a response, which is a fact about the transport the turn would otherwise round to "fine".
    public int Attempts { get; init; } = 1;

    // Whether the answer came back as the model wrote it, and if a stream was asked for and the whole call answered instead, why.
    public bool Streamed { get; init; }

    public string StreamFallback { get; init; } = string.Empty;

    // False when the model ended with GenerateModelCall's no-answer tag, which fnGenerate takes off before anyone reads the answer.
    public bool Answered { get; init; } = true;

    public string Summary
        => $"Answered on {Model}; stopped because {StopReason}; {Cost.Display}";

    // Log lines typed to the function that answered, so fnGenerate keeps its own rows.
    public IReadOnlyList<(string Type, string Line)> ToTypedLogLines()
    {
        var lines = new List<(string, string)>();

        foreach (var call in Submit.Calls)
        {
            string route = string.IsNullOrWhiteSpace(call.Function) ? "(function unreported)" : call.Function;
            string model = string.IsNullOrWhiteSpace(call.Model) ? "(model unreported)" : call.Model;

            lines.Add((
                LogTypes.Process,
                $"{StageNames.Submit} · {call.Step} through {route} on {model} " +
                $"({call.Milliseconds}ms, {call.Tokens.Total} tokens, {call.Cost.Display})"));
        }

        return lines;
    }
}

public sealed record CompletionOutcome(
    Completion? Completion,
    string? Error,
    string? FailedStep,
    TimeSpan Elapsed)
{
    public static CompletionOutcome None(string? error = null, TimeSpan elapsed = default, string? failedStep = null)
        => new(null, error, failedStep, elapsed);

    public bool Completed => Completion != null;

    // How the turn's TurnConfigurations row write went: "written", why it was skipped, or why it failed.
    // Best effort, set by TurnRunner after the answer is paid for, so a missing row has a stated reason.
    public string? ConfigurationOutcome { get; init; }

    // How many times Submit was called, whether or not it ended in an answer. Carried here as well as
    // on the Completion because a turn that failed twice has no Completion to carry it.
    public int Attempts { get; init; } = 1;
}

// The step names a turn is built from. Submit is the one model call; the rest are what the chat
// declares as steps, so sections and fillers cannot disagree.
public static class TurnSteps
{
    public const string Submit = "submit";

    public const string Answer = "answer";
}

public sealed class TurnException : Exception
{
    public TurnException(string message, string? failedStep = null) : base(message)
    {
        FailedStep = failedStep;
    }

    public TurnException(string message, Exception inner, string? failedStep = null) : base(message, inner)
    {
        FailedStep = failedStep;
    }

    // WHICH STEP, because "the turn failed" and "Submit could not reach the model" want different
    // responses from a person reading it, and a message alone cannot tell them apart.
    public string? FailedStep { get; }

    // How many times the step was called before it was given up on, so a turn that failed twice on the
    // connection reads differently from one that was refused once.
    public int Attempts { get; init; } = 1;
}
