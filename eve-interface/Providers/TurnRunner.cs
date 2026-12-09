using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using maas.Data;
using maas.Diagnostics;

namespace maas.Providers;

// fnGenerate writes the Costs row itself; this class writes only the TurnConfigurations row, once per delivered turn.
public static class TurnRunner
{
    // The AnswerSentenceLimit column the phone filled; every turn now writes 0, which the column reads as no limit, because the schema only appends.
    public const int NoAnswerSentenceLimit = 0;

    // Writes the turn's one TurnConfigurations row, through the Data Explorer command path the caller hands in.
    public delegate Task WriteConfiguration(TurnConfigurationCapture row, CancellationToken cancellationToken);

    // A failure becomes CompletionOutcome.None rather than an exception, so the caller decides what a failed answer shows;
    // a cancelled turn is rethrown, so no fabricated row enters the corpus.
    public static async Task<CompletionOutcome> RunBestEffortAsync(
        GenerateClient? processor,
        string personPrompt,
        string enrichedPrompt,
        string model,
        string channel,
        string turnId = "",
        AppLog? log = null,
        WriteConfiguration? writeConfiguration = null,
        int answerSentenceLimit = NoAnswerSentenceLimit,
        string baselineModel = "",
        string caller = CostCallers.Submit,
        string thinking = ModelThinking.ModelDefault,
        Func<string, CancellationToken, Task>? onText = null,
        IReadOnlyList<ConversationTurn>? thread = null,
        string threadMode = ThreadModes.Unthreaded,
        CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();

        using var scope = AppLog.Turn(channel, turnId);

        CompletionOutcome outcome;

        if (processor == null)
        {
            outcome = CompletionOutcome.None($"the {StageNames.Submit} client is not configured");
        }
        else
        {
            try
            {
                var completion = await RunAsync(
                    processor, personPrompt, enrichedPrompt, model, channel, turnId, caller, thinking, onText, thread, threadMode, cancellationToken)
                    .ConfigureAwait(false);

                if (completion.StreamFallback.Length > 0)
                    log?.Error($"{StageNames.Submit} was asked to stream and answered whole instead: {completion.StreamFallback}", LogTypes.Complete);
                timer.Stop();

                log?.Info(completion.Summary, LogTypes.Complete);
                foreach (var (type, line) in completion.ToTypedLogLines())
                    log?.Info(line, type);

                outcome = new CompletionOutcome(completion, null, null, timer.Elapsed) with { Attempts = completion.Attempts };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A barge-in is not a delivered turn: no answer, and no configuration row.
                throw;
            }
            catch (TurnException ex)
            {
                timer.Stop();

                // The outcome carries the trimmed chain a caller shows; the log takes the cause untrimmed, because a function's error body sits past the 200 characters each link keeps.
                string logged = ex.InnerException is null ? ex.Message : FailureChain.DescribeComplete(ex.InnerException);
                log?.Error(
                    $"{StageNames.Submit} failed at step '{ex.FailedStep ?? "unknown"}' after {timer.ElapsedMilliseconds}ms: {logged}",
                    LogTypes.Complete);
                outcome = CompletionOutcome.None(ex.Message, timer.Elapsed, ex.FailedStep) with { Attempts = ex.Attempts };
            }
            catch (Exception ex)
            {
                timer.Stop();
                string chain = FailureChain.Describe(ex);
                log?.Error($"{StageNames.Submit} failed after {timer.ElapsedMilliseconds}ms: {chain}", LogTypes.Complete);
                outcome = CompletionOutcome.None(chain, timer.Elapsed);
            }
        }

        // Reported on the result, never raised, because the answer has already been paid for.
        string configurationOutcome = await WriteConfigurationRowBestEffortAsync(
            writeConfiguration,
            outcome.Completion?.Model ?? model,
            channel,
            turnId,
            baselineModel,
            answerSentenceLimit,
            thinking,
            log,
            cancellationToken).ConfigureAwait(false);

        return outcome with { ConfigurationOutcome = configurationOutcome };
    }

    // personPrompt and enrichedPrompt stay two arguments, eve-documentation/DECISIONS.md#decision-the-persons-words-and-the-packed-prompt-stay-two-values;
    // thread is the earlier turns, empty when Unthreaded, eve-documentation/DECISIONS.md#decision-threaded-means-eve-sends-the-earlier-turns-on-every-vendor.
    public static async Task<Completion> RunAsync(
        GenerateClient processor,
        string personPrompt,
        string enrichedPrompt,
        string model,
        string channel,
        string turnId = "",
        string caller = CostCallers.Submit,
        string thinking = ModelThinking.ModelDefault,
        Func<string, CancellationToken, Task>? onText = null,
        IReadOnlyList<ConversationTurn>? thread = null,
        string threadMode = ThreadModes.Unthreaded,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(processor);

        if (string.IsNullOrWhiteSpace(enrichedPrompt))
            throw new TurnException("There is no enriched prompt to submit.", TurnSteps.Submit);

        var timer = Stopwatch.StartNew();

        GenerateResult? submit = null;
        int attempts = 1;
        bool streamed = false;
        string streamFallback = string.Empty;
        string answeringCaller = string.IsNullOrWhiteSpace(caller) ? CostCallers.Submit : caller;

        // Streamed when the channel asks: each piece goes to onText as the model writes it.
        // A stream that fails before its first word falls back to the whole call, since nothing has been heard yet; one that fails after cannot.
        if (onText is not null)
        {
            bool heard = false;
            try
            {
                submit = await processor.GenerateStreamingAsync(
                    enrichedPrompt,
                    model,
                    answeringCaller,
                    async (piece, token) =>
                    {
                        heard = true;
                        await onText(piece, token).ConfigureAwait(false);
                    },
                    channel ?? string.Empty,
                    turnId ?? string.Empty,
                    thinking,
                    thread,
                    threadMode,
                    cancellationToken).ConfigureAwait(false);
                streamed = true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (!heard)
            {
                streamFallback = FailureChain.Describe(ex);
            }
            catch (Exception ex)
            {
                throw new TurnException(FailureChain.Describe(ex), ex, TurnSteps.Submit) { Attempts = attempts };
            }
        }

        // One more try, only for a connection that never carried a response; the call is not streamed, so a
        // second attempt cannot duplicate any part of an answer.
        while (submit is null)
        {
            try
            {
                submit = await processor.GenerateAsync(
                    prompt: enrichedPrompt,
                    interpretation: string.Empty,
                    context: string.Empty,
                    model: model,
                    caller: answeringCaller,
                    maxTokens: 0,
                    instruction: string.Empty,
                    ledger: null,
                    channel: channel ?? string.Empty,
                    turnId: turnId ?? string.Empty,
                    thinking: thinking,
                    thread: thread,
                    threadMode: threadMode,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (attempts < SubmitAttempts && FailureChain.IsConnectionFailure(ex))
                {
                    attempts++;
                    continue;
                }

                throw new TurnException(FailureChain.Describe(ex), ex, TurnSteps.Submit) { Attempts = attempts };
            }
        }

        if (submit.Response is not { Length: > 0 } answer)
            throw new TurnException(
                submit.Failure?.Message ?? "Submit returned no answer.", TurnSteps.Submit) { Attempts = attempts };

        var submitCall = new CompletionCall(
            TurnSteps.Submit,
            submit.Model,
            streamed ? GenerateClient.StreamFunctionName : GenerateClient.FunctionName,
            Tokens(submit.Usage),
            CompletionCost.Unpriced,
            submit.InFunctionMs);

        timer.Stop();

        var calls = new List<CompletionCall> { submitCall };

        var sent = new CompletionSubmit(
            enrichedPrompt,
            TurnPromptSource.Enriched,
            answer,
            calls,
            Sum(calls),
            CompletionCost.Unpriced,
            (int)timer.ElapsedMilliseconds);

        // A second try is reported even when it worked, because it is evidence about the transport.
        return new Completion(
            answer,
            "the answer was delivered",
            TurnSteps.Answer,
            string.Empty,
            submit.Model,
            personPrompt ?? string.Empty,
            enrichedPrompt,
            sent,
            Sum(calls),
            CompletionCost.Unpriced,
            (int)timer.ElapsedMilliseconds,
            string.Empty,
            timer.Elapsed)
        {
            Attempts = attempts,
            Streamed = streamed,
            StreamFallback = streamFallback,
            Answered = submit.Answered
        };
    }

    // Two: the one the turn was asked for and the one the transport is given to make good on. The same
    // count AnalyzeStore gives an Analyze row, because it is the same judgement about the same hosts.
    private const int SubmitAttempts = 2;

    // Returns a sentence for the result object: written, or not written and why.
    private static async Task<string> WriteConfigurationRowBestEffortAsync(
        WriteConfiguration? writeConfiguration,
        string submitModel,
        string channel,
        string turnId,
        string baselineModel,
        int answerSentenceLimit,
        string thinking,
        AppLog? log,
        CancellationToken cancellationToken)
    {
        // Both channels can write, so an absent writer means this one has no Event Hub to send to yet,
        // which loses the row and is reported as a fault.
        if (writeConfiguration == null)
        {
            const string unconfigured = "not written: this channel has no Event Hub connection";
            log?.Error($"The TurnConfigurations row could not be written: {unconfigured}", LogTypes.Complete);
            return unconfigured;
        }

        try
        {
            var row = BuildConfigurationRecord(submitModel, channel, turnId, baselineModel, answerSentenceLimit, thinking);

            await writeConfiguration(row, cancellationToken).ConfigureAwait(false);
            return "written";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The answer is already delivered; a cancel during the bookkeeping is not the turn's problem.
            return "the configuration row write was cancelled";
        }
        catch (Exception ex)
        {
            string chain = FailureChain.Describe(ex);
            log?.Error($"The TurnConfigurations row could not be written: {chain}", LogTypes.Complete);
            return $"failed: {chain}";
        }
    }

    // Every column is written, the retired Refine, Judge, Repack and Learn as "":
    // eve-documentation/DECISIONS.md#decision-schema-changes-may-only-append.
    // baselineModel is the default family's exact id at the time of the turn, which Baseline records; Thinking is "" for the model's default.
    internal static TurnConfigurationCapture BuildConfigurationRecord(
        string submitModel,
        string channel,
        string turnId,
        string baselineModel,
        int answerSentenceLimit = NoAnswerSentenceLimit,
        string thinking = ModelThinking.ModelDefault,
        DateTimeOffset? timestamp = null)
    {
        string baseline = baselineModel?.Trim() ?? string.Empty;
        // An empty model means the baseline, so the row names what ran rather than what was sent.
        string submit = string.IsNullOrWhiteSpace(submitModel) ? baseline : submitModel.Trim();
        string none = string.Empty;
        return new TurnConfigurationCapture(
            timestamp ?? DateTimeOffset.UtcNow, turnId ?? none, channel ?? none, baseline,
            none, none, submit, AnsweringModels.SourceOf(submitModel, baseline),
            none, none, "recorded", none,
            none, none, none, none,
            none, none, none, none,
            answerSentenceLimit, none, none, ModelThinking.Normalize(thinking));
    }

    private static CompletionTokens Tokens(TokenUsage usage)
        => new(usage.InputTokens, usage.CacheWriteInputTokens, usage.CacheReadInputTokens, usage.OutputTokens);

    private static CompletionTokens Sum(IReadOnlyList<CompletionCall> calls)
    {
        int input = 0, cacheWrite = 0, cacheRead = 0, output = 0;

        foreach (var call in calls)
        {
            input += call.Tokens.Input;
            cacheWrite += call.Tokens.CacheWrite;
            cacheRead += call.Tokens.CacheRead;
            output += call.Tokens.Output;
        }

        return new CompletionTokens(input, cacheWrite, cacheRead, output);
    }
}

// Where the prompt a round submitted came from, kept named because recorded Transcripts rows carry another value.
public static class TurnPromptSource
{
    public const string Enriched = "enriched";
}
