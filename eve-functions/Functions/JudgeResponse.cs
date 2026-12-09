using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;

namespace maas.Functions;

// judge_response: receives the question, the expected answer, the response and the judge model; makes the judge's one model call through fnGenerate,
// so its Costs row is written like any other's, under the Caller "judge", and returns the scores, each reason and the cost.
// eve-documentation/DECISIONS.md#decision-the-response-judge-grades-each-benchmark-answer-once
// The judge's reply read into scores: null scores with the problem when the reply was refused or could not be read.
public sealed record JudgeScore(JudgeReply Reply, JudgmentScores? Scores, string Problem)
{
    // The one reading of a reply, so every caller of the judge scores it the same way.
    public static JudgeScore Of(JudgeReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        string problem = string.Empty;
        var scores = reply.Ok ? ResponseJudge.Parse(reply.Text, out problem) : null;
        return new JudgeScore(reply, scores, reply.Ok ? problem : reply.Error);
    }
}

public sealed class JudgeResponse
{
    private readonly Func<GenerateArguments, CancellationToken, Task<JsonObject>> _process;
    private readonly Func<CancellationToken, Task<CostRateTable>> _readRates;
    private readonly Func<DateTimeOffset> _utcNow;

    public JudgeResponse(
        Func<GenerateArguments, CancellationToken, Task<JsonObject>> process,
        Func<CancellationToken, Task<CostRateTable>> readRates,
        Func<DateTimeOffset>? utcNow = null)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
        _readRates = readRates ?? throw new ArgumentNullException(nameof(readRates));
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<JudgeScore> ScoreAsync(JudgeRequest request, string model, string turnId, CancellationToken cancellationToken)
        => JudgeScore.Of(await JudgeAsync(request, model, turnId, cancellationToken).ConfigureAwait(false));

    // The model is the trial's, the Judge seat as it stood when the trial was queued.
    public Task<JudgeReply> JudgeAsync(JudgeRequest request, string model, string turnId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return AskAsync(ResponseJudge.BuildPrompt(request), ResponseJudge.Instruction, ResponseJudge.MaxTokens, ResponseJudge.Caller, "judge", model, turnId, cancellationToken);
    }

    // The note on why a run's passes differ, on the run's Judge model, through the same one call as a judgment; it writes no score.
    // eve-documentation/DECISIONS.md#decision-a-run-is-a-row-of-its-own-beside-its-evaluation
    public Task<JudgeReply> NoteAsync(string prompt, string model, string runId, CancellationToken cancellationToken)
        => AskAsync(prompt, RunNote.Instruction, RunNote.MaxTokens, RunNote.Caller, "note", model, runId, cancellationToken);

    private async Task<JudgeReply> AskAsync(string prompt, string instruction, int maxTokens, string caller, string what, string model, string turnId, CancellationToken cancellationToken)
    {
        string judgeModel = (model ?? string.Empty).Trim();
        if (judgeModel.Length == 0)
            return new JudgeReply(false, string.Empty, string.Empty, string.Empty, null, ResponseJudge.NoJudgeModel);

        var askedAt = _utcNow();
        JsonObject output;
        try
        {
            output = await _process(new GenerateArguments(
                Prompt: prompt,
                Interpretation: string.Empty,
                Context: string.Empty,
                Model: judgeModel,
                MaxTokens: maxTokens,
                Instruction: instruction,
                Caller: caller,
                Channel: CostChannels.Automated,
                TurnId: turnId), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new JudgeReply(false, string.Empty, judgeModel, string.Empty, null, $"fnGenerate could not make the {what}'s call: " + ExceptionText.Of(exception));
        }

        string answeredOn = JsonKinds.StringOrNull(output["model"]) is { Length: > 0 } reported ? reported : judgeModel;
        var usage = output["usage"] as JsonObject;
        decimal? cost = usage is null ? null : await PriceAsync(usage, answeredOn, caller, askedAt, cancellationToken).ConfigureAwait(false);
        string tokens = usage?.ToJsonString() ?? string.Empty;

        if (!JsonKinds.IsTruthy(output["ok"]))
        {
            var failure = output["failure"] as JsonObject;
            string said = JsonKinds.StringOrNull(failure?["message"]) is { Length: > 0 } message ? message : JsonKinds.StringOrNull(failure?["kind"]) ?? "no reason was given";
            return new JudgeReply(false, string.Empty, answeredOn, tokens, cost, $"the {what}'s model call failed: " + said);
        }

        return new JudgeReply(true, JsonKinds.StringOrNull(output["response"]) ?? string.Empty, answeredOn, tokens, cost, string.Empty);
    }

    // Priced from Rates as run_turn prices a turn; a missing rate leaves the cost unpriced rather than zero.
    private async Task<decimal?> PriceAsync(JsonObject usage, string model, string caller, DateTimeOffset when, CancellationToken cancellationToken)
    {
        if (!JsonKinds.IsTruthy(usage["measured"]))
            return null;

        CostRateTable rates;
        try
        {
            rates = await _readRates(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        var priced = new CostLedger(rates).Price(new CostEntry(
            when, caller, CostChannels.Automated, model,
            Whole(usage["inputTokens"]), Whole(usage["cacheWriteInputTokens"]), Whole(usage["cacheReadInputTokens"]), Whole(usage["outputTokens"])));
        return priced.Cost;
    }

    private static int Whole(JsonNode? node)
        => JsonKinds.TryReadInteger(node, out long value) ? (int)Math.Clamp(value, 0, int.MaxValue) : 0;
}
