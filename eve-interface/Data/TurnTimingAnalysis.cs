using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace eve.Data;

// Where a turn's time went, read from the timings every turn records in Payload.Timings, for the Transcript tab's stage strip and each row's bar.
// eve-documentation/DECISIONS.md#decision-every-turn-records-its-timings
public static class TurnTimingAnalysis
{

    // The channels the tab can show; an empty channel is every channel.
    public static readonly IReadOnlyList<ChannelChoice> Channels =
    [
        new("All channels", string.Empty),
        new("App", CostChannels.Windows),
    ];

    // The stages a turn passes through, in the order it passes through them; the app prices before Deliver, and Synthesize is an old phone turn's.
    public static readonly IReadOnlyList<string> StageOrder =
        [TurnTimings.Analyze, TurnTimings.Enrich, TurnTimings.Submit, TurnTimings.MemoryParameters, TurnTimings.Pricing, TurnTimings.Synthesize, TurnTimings.Deliver];

    // The headline: from the prompt being complete to the answer reaching the person on screen.
    public const string PromptToAnswer = "Prompt to answer";

    // A step's line in the stage strip is its stage and its name, so it sorts beside its stage.
    public const string StepSeparator = ": ";

    // An old phone turn's wait before the clock started, on lines of their own because no span can hold them.
    public const string Before = "Before the clock";
    public const string BeforeTurnPause = Before + StepSeparator + "turn pause";
    public const string BeforeTranscribe = Before + StepSeparator + "transcribe";

    // The Kusto filter for a channel, or nothing for every channel; the value is one of Channels', never typed.
    public static string ChannelFilter(string? channel)
        => string.IsNullOrEmpty(channel) || !Channels.Any(choice => choice.Channel == channel)
            ? string.Empty
            : $"\n| where tostring(Payload.Channel) == {KustoText.Quote(channel)}";

    // Per stage over the range: how many turns ran it and its median and 90th percentile, beside the headline number.
    // Steps get lines of their own so nothing is counted twice; silence is summed per turn so its line is what one caller heard.
    public static string StagesQuery(int days, string? channel = null)
        => $@"let timedTurns = {EveTables.Transcripts}
| where Role == '{TranscriptRoles.Exchange}'{ChannelFilter(channel)}
| where Timestamp > ago({Days(days)}d)
| where isnotnull(Payload.Timings);
timedTurns
| where isnotnull(Payload.Timings.PromptToAnswerMs)
| summarize Turns = dcount(TranscriptId), MedianMs = percentile(tolong(Payload.Timings.PromptToAnswerMs), 50), P90Ms = percentile(tolong(Payload.Timings.PromptToAnswerMs), 90)
| extend Stage = '{PromptToAnswer}'
| union (timedTurns
    | mv-expand Span = Payload.Timings.Spans
    | where isempty(tostring(Span.Step))
    | summarize Turns = dcount(TranscriptId), MedianMs = percentile(tolong(Span.Ms), 50), P90Ms = percentile(tolong(Span.Ms), 90) by Stage = tostring(Span.Stage))
| union (timedTurns
    | mv-expand Span = Payload.Timings.Spans
    | where tostring(Span.Step) in ('{TurnTimings.FirstWord}', '{TurnTimings.FirstSentence}')
    | summarize Turns = dcount(TranscriptId), MedianMs = percentile(tolong(Span.Ms), 50), P90Ms = percentile(tolong(Span.Ms), 90) by Stage = strcat(tostring(Span.Stage), '{StepSeparator}', tostring(Span.Step)))
| union (timedTurns
    | mv-expand Span = Payload.Timings.Spans
    | where tostring(Span.Step) == '{TurnTimings.Silence}'
    | summarize SilenceMs = sum(tolong(Span.Ms)) by TranscriptId
    | summarize Turns = dcount(TranscriptId), MedianMs = percentile(SilenceMs, 50), P90Ms = percentile(SilenceMs, 90)
    | extend Stage = '{TurnTimings.Deliver}{StepSeparator}{TurnTimings.Silence}')
| union (timedTurns
    | where isnotnull(Payload.Timings.Before.TurnPauseMs)
    | summarize Turns = dcount(TranscriptId), MedianMs = percentile(tolong(Payload.Timings.Before.TurnPauseMs), 50), P90Ms = percentile(tolong(Payload.Timings.Before.TurnPauseMs), 90)
    | extend Stage = '{BeforeTurnPause}')
| union (timedTurns
    | where isnotnull(Payload.Timings.Before.TranscribeMs)
    | summarize Turns = dcount(TranscriptId), MedianMs = percentile(tolong(Payload.Timings.Before.TranscribeMs), 50), P90Ms = percentile(tolong(Payload.Timings.Before.TranscribeMs), 90)
    | extend Stage = '{BeforeTranscribe}')
| where Turns > 0
| project Stage, Turns, MedianMs, P90Ms";

    // The headline first, then the wait before the clock, then each stage with its steps beside it, then any stage the order does not name.
    public static IReadOnlyList<StageTimingSummary> ReadStages(IReadOnlyList<KustoRow> rows)
        => (rows ?? []).Select(row => new StageTimingSummary(
                row.Text("Stage") ?? string.Empty,
                row.Int("Turns"),
                Long(row.Text("MedianMs")),
                Long(row.Text("P90Ms"))))
            .OrderBy(stage => Position(stage.Stage))
            .ThenBy(stage => stage.Stage, StringComparer.Ordinal)
            .ToArray();

    private static double Position(string stage)
    {
        if (stage == PromptToAnswer)
            return -2;

        if (stage.StartsWith(Before, StringComparison.Ordinal))
            return -1;

        int separator = stage.IndexOf(StepSeparator, StringComparison.Ordinal);
        string parent = separator > 0 ? stage[..separator] : stage;
        int at = StageOrder.ToList().IndexOf(parent);
        return (at >= 0 ? at : StageOrder.Count) + (separator > 0 ? 0.5 : 0);
    }

    // A stage's own span, never its steps, in the order the turn reached them.
    public static IReadOnlyList<TimingSpan> StageSpans(RecordedTurnTiming? turn)
        => (turn?.Spans ?? []).Where(span => span.Step.Length == 0).OrderBy(span => span.StartMs).ToArray();

    // A step's own span, or null when the turn did not record it.
    public static TimingSpan? StepSpan(RecordedTurnTiming? turn, string stage, string step)
        => (turn?.Spans ?? []).FirstOrDefault(span => span.Stage == stage && span.Step == step);

    // The turn's bar to scale, up to the answer reaching the person: each stage that started before it, in order, with an empty piece for any wait between two.
    // A stage's piece ends where the next one starts, so overlapping stages show what the turn was waiting on; Deliver is after the clock stopped and is not drawn.
    public static IReadOnlyList<TimingBarPiece> Bar(RecordedTurnTiming turn, double pixelsPerSecond)
    {
        var pieces = new List<TimingBarPiece>();
        long clockStart = ClockStart(turn);
        var spans = StageSpans(turn).Where(span => span.Stage != TurnTimings.Deliver)
            .Select(span => span with { StartMs = span.StartMs - clockStart }).ToArray();
        long end = AnswerMs(turn) ?? spans.Select(span => span.StartMs + span.Ms).DefaultIfEmpty(0).Max();
        spans = spans.Where(span => span.StartMs < end).ToArray();
        long at = 0;

        for (int index = 0; index < spans.Length; index++)
        {
            var span = spans[index];
            long start = Math.Max(span.StartMs, at);
            if (start > at)
                pieces.Add(new TimingBarPiece(string.Empty, Pixels(start - at, pixelsPerSecond), start - at));

            long stop = Math.Min(span.StartMs + span.Ms, end);
            if (index + 1 < spans.Length)
                stop = Math.Min(stop, Math.Max(spans[index + 1].StartMs, start));
            if (stop > start)
                pieces.Add(new TimingBarPiece(span.Stage, Pixels(stop - start, pixelsPerSecond), stop - start) { StageMs = span.Ms });
            at = Math.Max(at, stop);
        }

        if (end > at)
            pieces.Add(new TimingBarPiece(string.Empty, Pixels(end - at, pixelsPerSecond), end - at));

        return pieces;
    }

    // Where a turn's clock really started: its first stage, so a turn whose stages were recorded on another clock and begin minutes in
    // still draws and totals as it happened; a turn timed from zero is unchanged.
    public static long ClockStart(RecordedTurnTiming? turn)
        => StageSpans(turn).Where(span => span.Stage != TurnTimings.Deliver).Select(span => span.StartMs).DefaultIfEmpty(0).Min();

    // From the prompt being complete to the answer reaching the person, read from the turn's own start.
    public static long? AnswerMs(RecordedTurnTiming? turn)
        => turn?.PromptToAnswerMs is { } ms ? Math.Max(0, ms - ClockStart(turn)) : null;

    // How long the bar stands for: to the answer where the turn timed it, else to the end of its last stage, as an MCP turn's Enrich, so a turn
    // with no answer on its clock still draws to scale.
    public static long BarMs(RecordedTurnTiming? turn)
        => AnswerMs(turn) ?? StageSpans(turn).Where(span => span.Stage != TurnTimings.Deliver)
            .Select(span => span.StartMs - ClockStart(turn) + span.Ms).DefaultIfEmpty(0).Max();

    private static double Pixels(long ms, double pixelsPerSecond) => Math.Max(0, ms / 1000.0 * pixelsPerSecond);

    // Where the turn's time went, in plain words, longest stage first.
    public static string Breakdown(RecordedTurnTiming turn)
        => string.Join(" · ", StageSpans(turn).OrderByDescending(span => span.Ms).Select(span => $"{span.Stage} {Seconds(span.Ms)}"));

    // How fast the model wrote once it had started: the answer's tokens over the time from its first text to the end of Submit.
    public static double? TokensPerSecond(RecordedTurnTiming turn)
    {
        var submit = StageSpans(turn).FirstOrDefault(span => span.Stage == TurnTimings.Submit);
        var firstWord = StepSpan(turn, TurnTimings.Submit, TurnTimings.FirstWord);
        if (submit is null || firstWord is null || turn.OutputTokens is not { } tokens || tokens <= 0)
            return null;

        long writingMs = submit.StartMs + submit.Ms - (firstWord.StartMs + firstWord.Ms);
        return writingMs > 0 ? tokens / (writingMs / 1000.0) : null;
    }

    public static int Words(string? text)
        => (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    // What the turn measured beyond its stages, each under its own header: what Submit waited on, how big the prompt and answer were,
    // the silences the caller heard, and what came before the clock. A turn recorded before these were measured has none.
    public static IReadOnlyList<HeaderedPart> MeasureParts(RecordedTurnTiming turn)
    {
        var parts = new List<HeaderedPart>();

        if (StepSpan(turn, TurnTimings.Submit, TurnTimings.FirstWord) is { } firstWord)
            parts.Add(new("First word", Seconds(firstWord.Ms)));
        if (StepSpan(turn, TurnTimings.Submit, TurnTimings.FirstSentence) is { } firstSentence)
            parts.Add(new("First sentence", Seconds(firstSentence.Ms)));
        if (TokensPerSecond(turn) is { } rate)
            parts.Add(new("Writing", $"{Math.Round(rate).ToString(CultureInfo.InvariantCulture)} tokens/s"));
        // Both counts under one header, so "tokens" is said once.
        var tokens = new List<string>();
        if (turn.InputTokens is { } input)
            tokens.Add($"{Count(input)} prompt ({Count(turn.CacheReadTokens ?? 0)} cached)");
        if (turn.OutputTokens is { } output)
            tokens.Add($"{Count(output)} answer ({Count(Words(turn.Response))} words)");
        if (tokens.Count > 0)
            parts.Add(new("Tokens", string.Join(", ", tokens)));

        // Silences are recorded only by a build that also records the first word, so without it "none" would be a guess.
        if (StepSpan(turn, TurnTimings.Submit, TurnTimings.FirstWord) is not null)
        {
            var silences = (turn.Spans ?? []).Where(span => span.Stage == TurnTimings.Deliver && span.Step == TurnTimings.Silence).ToArray();
            parts.Add(new("Silences", silences.Length == 0
                ? "none"
                : $"{silences.Length}, {Seconds(silences.Sum(span => span.Ms))} in all"));
        }

        if (turn.Before is { } before)
        {
            string transcribe = before.TranscribeMs is { } ms ? $", transcribe {Seconds(ms)}" : string.Empty;
            parts.Add(new(Before, $"turn pause {Seconds(before.TurnPauseMs)}{transcribe}, queued {Seconds(before.QueuedMs)}"));
        }

        return parts;
    }

    // An MCP turn's time is enrich_prompt's, read from the steps its kept Packed Prompt lists, "• query transcripts: 2329 ms (872–3201)" under
    // "Took 6171 ms": each step a piece of the bar, so where the time went is read from the bar itself; steps that ran side by side show as the
    // one each gave way to.
    private static readonly System.Text.RegularExpressions.Regex EnrichStep = new(@"^[•\s]*(?<name>[^:]+): (?<ms>\d+) ms \((?<start>\d+)[–-](?<end>\d+)\)$");
    private static readonly System.Text.RegularExpressions.Regex EnrichTook = new(@"^Took (?<ms>\d+) ms$");

    public static IReadOnlyList<TimingSpan> FromEnrichSteps(string? packedPrompt)
    {
        long? took = null;
        var steps = new List<TimingSpan>();
        foreach (string raw in (packedPrompt ?? string.Empty).ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (EnrichTook.Match(line) is { Success: true } total)
                took = long.Parse(total.Groups["ms"].Value, CultureInfo.InvariantCulture);
            else if (took is not null && EnrichStep.Match(line) is { Success: true } step)
            {
                long start = long.Parse(step.Groups["start"].Value, CultureInfo.InvariantCulture);
                steps.Add(new TimingSpan(step.Groups["name"].Value.Trim(), string.Empty, start, long.Parse(step.Groups["ms"].Value, CultureInfo.InvariantCulture)));
            }
        }
        return took is null ? [] : steps;
    }

    // The steps the answer waited on, each named with its time, for the chart that orders them longest first.
    public static IReadOnlyList<ChartPart> RealTimeSteps(RecordedTurnTiming? turn)
        => StageSpans(turn).Where(span => span.Ms > 0).Select(span => new ChartPart($"{DisplayName(span.Stage)} {Seconds(span.Ms)}", span.Ms)).ToArray();

    public static string RealTimeTitle(RecordedTurnTiming? turn) => $"Real time: {Seconds(BarMs(turn))}";

    // What ran after the answer, a step once it has landed and none while it is pending.
    public static IReadOnlyList<ChartPart> AfterSteps(DateTimeOffset said, DateTimeOffset? summarizedAt)
        => summarizedAt is { } done ? [new ChartPart($"summarize and embed {Seconds(Took(said, done))}", Took(said, done))] : [];

    public static string AfterTitle(DateTimeOffset said, DateTimeOffset? summarizedAt)
        => summarizedAt is { } done ? $"After the turn: {Seconds(Took(said, done))}" : "After the turn: pending";

    private static long Took(DateTimeOffset said, DateTimeOffset done) => (long)Math.Max(0, (done - said).TotalMilliseconds);

    public static string Measures(RecordedTurnTiming turn)
        => string.Join(" · ", MeasureParts(turn).Select(part => $"{part.Header}: {part.Value}"));

    // What a reader sees a stage called: the recorded name is the verb the code and diagram use, and the screen says "Analysis".
    public static string DisplayName(string stage)
        => stage == TurnTimings.Analyze ? "Analysis" : stage;

    // A line of the stage strip in screen words: its stage's display name, then the step after the separator.
    public static string DisplayLine(string line)
    {
        int separator = (line ?? string.Empty).IndexOf(StepSeparator, StringComparison.Ordinal);
        return separator > 0 ? DisplayName(line![..separator]) + line[separator..] : DisplayName(line ?? string.Empty);
    }

    // About five pixels a character at the bar's 9-point labels; only used to centre a label over its piece, which it may run past.
    public const double BarCharacterWidth = 5.0;

    public static double CentredLeft(string text, double width) => (width - (text ?? string.Empty).Length * BarCharacterWidth) / 2;

    // The stages the bar does not draw, said as facts of their own: Deliver, which runs after the clock stops, and any stage that began after it.
    public static IReadOnlyList<HeaderedPart> StagesOffTheBar(RecordedTurnTiming turn)
    {
        var drawn = Bar(turn, pixelsPerSecond: 1).Select(piece => piece.Stage).ToHashSet(StringComparer.Ordinal);
        return StageSpans(turn).Where(span => !drawn.Contains(span.Stage)).Select(span => new HeaderedPart(DisplayName(span.Stage), Seconds(span.Ms))).ToArray();
    }

    // Everything a row says about its time beyond the bar, each under its own header: the stages the bar does not draw, then the measures.
    // Enrich's own steps are left to the chat bubble, which shows them; on the row they were detail nobody read.
    public static IReadOnlyList<HeaderedPart> TimingParts(RecordedTurnTiming turn)
    {
        var parts = new List<HeaderedPart>(StagesOffTheBar(turn));
        parts.AddRange(MeasureParts(turn));
        return parts;
    }

    public static string Seconds(long? ms)
        => ms is { } value ? (value / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s" : "—";

    private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    // The spans as Transcribe wrote them; a missing or damaged value reads as no spans rather than failing the row.
    public static IReadOnlyList<TimingSpan> ReadSpans(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            if (JsonNode.Parse(json) is not JsonArray spans)
                return [];

            return spans.OfType<JsonObject>()
                .Select(span => new TimingSpan(
                    Text(span, "Stage"),
                    Text(span, "Step"),
                    Number(span, "StartMs") ?? 0,
                    Number(span, "Ms") ?? 0))
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static BeforeTheClock? ReadBefore(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            if (JsonNode.Parse(json) is not JsonObject before || Number(before, "TurnPauseMs") is not { } pause)
                return null;

            return new BeforeTheClock(pause, Number(before, "TranscribeMs"), Number(before, "QueuedMs") ?? 0);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Days(int days) => Math.Max(1, days).ToString(CultureInfo.InvariantCulture);

    public static long? Long(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? (long)Math.Round(value) : null;

    private static string Text(JsonObject owner, string name)
        => owner[name] is JsonValue value && value.TryGetValue(out string? text) ? text ?? string.Empty : string.Empty;

    private static long? Number(JsonObject owner, string name)
        => owner[name] is JsonValue value && value.TryGetValue(out long number) ? number
            : owner[name] is JsonValue other && other.TryGetValue(out double real) ? (long)Math.Round(real)
            : null;
}

// One fact on a transcript row's footer: a header said in bold, then its value; StartsLine puts it at the head of a new line.
// One part of a bar chart: its label, as it reads above the bar, and its size, which orders it and sets its width.
public sealed record ChartPart(string Label, long Value);

public sealed record HeaderedPart(string Header, string Value)
{
    public bool StartsLine { get; init; }
}

// One of the channels the tab can show: its label, and the Payload.Channel value it filters on, empty for every channel.
public sealed record ChannelChoice(string Label, string Channel);

// One turn's clock as the tab reads it: the headline number, every recorded span, what came before the clock and the answer's tokens.
public sealed record RecordedTurnTiming(long? PromptToAnswerMs, IReadOnlyList<TimingSpan> Spans)
{
    public string Response { get; init; } = string.Empty;

    public BeforeTheClock? Before { get; init; }

    // The answer's own Costs row; null when the turn has none, which an older turn or an unmeasured call can lack.
    public long? InputTokens { get; init; }

    public long? CacheReadTokens { get; init; }

    public long? OutputTokens { get; init; }

    public bool HasTimings => PromptToAnswerMs is not null || Spans.Count > 0;
}

// One piece of a turn's bar: the stage it shows, or empty for a wait between stages, its width and the milliseconds it stands for.
public sealed record TimingBarPiece(string Stage, double Width, long Ms)
{
    // The stage's whole length, which its piece says: longer than Ms when the next stage started before this one ended.
    public long StageMs { get; init; }
}

// One line of the stage strip: how many turns ran the stage, and its median and 90th percentile over the range.
public sealed record StageTimingSummary(string Stage, int Turns, long? MedianMs, long? P90Ms);
