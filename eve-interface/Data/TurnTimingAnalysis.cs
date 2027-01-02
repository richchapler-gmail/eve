using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace maas.Data;

// Where a turn's time went, read from the timings every turn records in Payload.Timings, for the Transcript tab's stage strip and each row's bar.
// decision-every-turn-records-its-timings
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

    // A turn's time on one clock, from the press to the last memory made: what the answer waited on, then what ran after it, each step where it ran and as long as it ran.
    // Real time ends when enrich_prompt kept the Packed Prompt, or, where that is not kept apart, when the turn was recorded. decision-a-turns-time-is-drawn-on-one-scale
    public static TurnTimeline Timeline(RecordedTurnTiming? turn, DateTimeOffset said, DateTimeOffset? summarizedAt, DateTimeOffset? packedPromptAt, IReadOnlyList<PromptSteps.Step>? steps = null)
    {
        long realMs = BarMs(turn), clockStart = ClockStart(turn);
        DateTimeOffset start = (packedPromptAt ?? said).AddMilliseconds(-realMs);
        long saidMs = Math.Max(realMs, (long)(said - start).TotalMilliseconds);
        var real = StageSpans(turn).Where(span => span.Stage != TurnTimings.Deliver)
            .Select(span => new TimelineStep(DisplayName(span.Stage), span.StartMs - clockStart, Math.Min(span.Ms, realMs - (span.StartMs - clockStart)))).Where(step => step.Ms >= 0).ToList();

        var work = (steps ?? []).Where(step => step.Asked is not null).GroupBy(step => step.Tier, StringComparer.Ordinal).SelectMany(tier => AtWork(start, tier.Key, tier)).ToList();
        // A turn from before Bronze's calls were timed has only when its chunks landed, its waits and all.
        if (summarizedAt is { } done && !work.Any(step => step.Name == PromptTable.BronzeChunk.Name))
            work.Add(new TimelineStep(PromptTable.BronzeChunk.Name, saidMs, Math.Max(0, (long)(done - start).TotalMilliseconds - saidMs)));

        var (after, later, reached) = (new List<TimelineStep>(), new List<TimelineStep>(), saidMs);
        foreach (var step in work.OrderBy(step => step.StartMs))
        {
            (later.Count > 0 || step.StartMs - reached > LaterPastMs ? later : after).Add(step);
            reached = Math.Max(reached, step.EndMs);
        }
        return new TurnTimeline(start, saidMs,
        [
            // No steps kept means enrich_prompt's record of the turn never landed, so the row says so rather than reading as no time at all.
            new TimelineRow("Real-Time", real.Count == 0 ? "none" : string.Empty, real, real.Count == 0 ? [] : Gaps(0, real, saidMs)),
            new TimelineRow("Async", after.Count > 0 ? string.Empty : later.Count > 0 ? "later" : "pending", after, Gaps(saidMs, after, null)),
        ], later);
    }

    // What ran longer than this after everything before it is told and not drawn, or a memory made the next day would leave the turn too small to see.
    private const long LaterPastMs = 600_000;

    // A wait this long is left empty and named; calls nearer together than it are one stretch of work.
    private const long GapMs = 1_000;

    private static List<TimelineGap> Gaps(long from, IReadOnlyList<TimelineStep> steps, long? answeredMs)
    {
        var gaps = new List<TimelineGap>();
        long reached = from;
        void Add(string what, long to)
        {
            if (to - reached >= GapMs)
                gaps.Add(new TimelineGap(what, reached, to - reached));
            reached = Math.Max(reached, to);
        }
        foreach (var step in steps)
        {
            Add(reached == from ? "Waiting to start" : "Waiting", step.StartMs);
            reached = Math.Max(reached, step.EndMs);
        }
        if (answeredMs is { } answered)
            Add("Answering", answered);
        return gaps;
    }

    private static List<TimelineStep> AtWork(DateTimeOffset start, string tier, IEnumerable<PromptSteps.Step> steps)
    {
        var work = new List<TimelineStep>();
        foreach (var call in steps.Select(step => step.Asked).OfType<PromptSteps.Call>().Distinct().OrderBy(call => call.AskedAt))
        {
            long from = Math.Max(0, (long)(new DateTimeOffset(DateTime.SpecifyKind(call.AskedAt, DateTimeKind.Utc)) - start).TotalMilliseconds), to = from + call.Milliseconds;
            if (work.Count > 0 && from - work[^1].EndMs < GapMs)
                work[^1] = work[^1] with { Ms = Math.Max(work[^1].Ms, to - work[^1].StartMs) };
            else
                work.Add(new TimelineStep(tier, from, call.Milliseconds));
        }
        return work;
    }

    // What a reader sees a stage called: the recorded name is the verb the code and diagram use, and the screen says "Analysis".
    public static string DisplayName(string stage)
        => stage == TurnTimings.Analyze ? "Analysis" : stage;

    public static string Seconds(long? ms)
        => ms is { } value ? (value / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " s" : "—";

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

// A turn's time on one clock: where its axis starts, when it was answered, its two rows, Real-Time then Async, and what ran too long after to be drawn with them.
public sealed record TurnTimeline(DateTimeOffset Start, long SaidMs, IReadOnlyList<TimelineRow> Rows, IReadOnlyList<TimelineStep> Later)
{
    // Where the one scale ends: at the last step's end, or the answer where nothing ran after it.
    public long EndMs => Math.Max(1, Rows.SelectMany(row => row.Steps).Select(step => step.EndMs).Append(SaidMs).Max());
}

// One row of a turn's time: its name, why it has no steps where it has none, its steps in the order they began, and the waits between them.
public sealed record TimelineRow(string Name, string None, IReadOnlyList<TimelineStep> Steps, IReadOnlyList<TimelineGap> Gaps)
{
    // From its first start to its last end, waits and all.
    public long? Ms => Steps.Count == 0 ? null : Steps.Max(step => step.EndMs) - Steps.Min(step => step.StartMs);
}

// One step on the clock: its name, where it began after the axis' start and how long it ran, both in milliseconds.
public sealed record TimelineStep(string Name, long StartMs, long Ms)
{
    public long EndMs => StartMs + Ms;
}

// A wait of a row, what it was for and where it stands on the clock.
public sealed record TimelineGap(string What, long StartMs, long Ms);

// One part of a bar chart: its label, as the legend reads it, and its size, which orders it and sets its width.
public sealed record ChartPart(string Label, long Value)
{
    // Which of the parts, laid end to end in order, lies at a share of the bar's width from its left; -1 off the bar.
    public static int At(IReadOnlyList<ChartPart> parts, double share)
    {
        double whole = parts.Sum(part => (double)part.Value);
        if (whole <= 0 || share < 0 || share > 1)
            return -1;
        double end = 0;
        for (int index = 0; index < parts.Count; index++)
        {
            end += parts[index].Value / whole;
            if (share <= end)
                return index;
        }
        return parts.Count - 1;
    }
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

// One line of the stage strip: how many turns ran the stage, and its median and 90th percentile over the range.
public sealed record StageTimingSummary(string Stage, int Turns, long? MedianMs, long? P90Ms);
