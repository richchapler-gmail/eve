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

    // Where the turn's time went, in plain words, longest stage first.
    public static string Breakdown(RecordedTurnTiming turn)
        => string.Join(" · ", StageSpans(turn).OrderByDescending(span => span.Ms).Select(span => $"{span.Stage} {Seconds(span.Ms)}"));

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

    // A turn's time on one clock: what the answer waited on, then what ran after it, each step where it ran, so the two rows share their axis.
    // Real time ends when enrich_prompt kept the Packed Prompt, or, where that is not kept apart, when the turn was recorded; a step that began
    // inside the one before it is drawn from that one's end, so the row reads as what the turn was waiting on.
    public static TurnTimeline Timeline(RecordedTurnTiming? turn, DateTimeOffset said, DateTimeOffset? summarizedAt, DateTimeOffset? packedPromptAt)
    {
        long realMs = BarMs(turn);
        long clockStart = ClockStart(turn);
        DateTimeOffset start = (packedPromptAt ?? said).AddMilliseconds(-realMs);
        var real = new List<TimelineStep>();
        long at = 0;
        foreach (var span in StageSpans(turn).Where(span => span.Stage != TurnTimings.Deliver))
        {
            long from = Math.Max(span.StartMs - clockStart, at);
            long to = Math.Min(span.StartMs - clockStart + span.Ms, realMs);
            if (to > from)
                real.Add(new TimelineStep(DisplayName(span.Stage), from, to - from));
            at = Math.Max(at, to);
        }
        var after = new List<TimelineStep>();
        if (summarizedAt is { } done)
        {
            long from = Math.Max(realMs, (long)(said - start).TotalMilliseconds);
            long to = Math.Max(from, (long)(done - start).TotalMilliseconds);
            after.Add(new TimelineStep("chunk and embed", from, to - from));
        }
        return new TurnTimeline(start,
        [
            // No steps kept means enrich_prompt's record of the turn never landed, so the lane says so rather than reading 0.0 s.
            new TimelineRow(real.Count == 0 ? "Real-Time: none" : $"Real-Time: {Seconds(realMs)}", real),
            new TimelineRow(summarizedAt is { } finished ? $"Async: {Seconds(Took(said, finished))}" : "Async: pending", after),
        ]);
    }

    // The lanes beneath Async: each metal the prompts were asked for after it, its chunks and then its nodes. Calls asked side by side are one stretch of work.
    private static readonly IReadOnlyList<(string Metal, IReadOnlyList<string> Tiers)> Metals = [(ChunkTiers.Silver, [PromptTable.SilverChunk.Name, PromptTable.SilverNode.Name]), (ChunkTiers.Gold, [PromptTable.GoldChunk.Name, PromptTable.GoldNode.Name])];

    public static TurnTimeline WithPrompts(TurnTimeline timeline, IReadOnlyList<PromptSteps.Step> steps)
    {
        var lanes = Metals.Select(metal => (metal.Metal, Steps: metal.Tiers.SelectMany(tier => AtWork(timeline.Start, tier, steps.Where(step => step.Tier == tier))).OrderBy(step => step.StartMs).ToList()));
        return timeline with { Rows = [.. timeline.Rows, .. lanes.Where(lane => lane.Steps.Count > 0).Select(lane => new TimelineRow($"{lane.Metal}: {Seconds(lane.Steps.Sum(step => step.Ms))}", lane.Steps))] };
    }

    private static List<TimelineStep> AtWork(DateTimeOffset start, string tier, IEnumerable<PromptSteps.Step> steps)
    {
        var work = new List<TimelineStep>();
        foreach (var call in steps.Select(step => step.Asked).OfType<PromptSteps.Call>().Distinct().OrderBy(call => call.AskedAt))
        {
            long from = Math.Max(0, (long)(new DateTimeOffset(DateTime.SpecifyKind(call.AskedAt, DateTimeKind.Utc)) - start).TotalMilliseconds), to = from + call.Milliseconds;
            if (work.Count > 0 && from <= work[^1].StartMs + work[^1].Ms)
                work[^1] = work[^1] with { Ms = Math.Max(work[^1].Ms, to - work[^1].StartMs) };
            else
                work.Add(new TimelineStep(tier, from, call.Milliseconds));
        }
        return work;
    }

    private static long Took(DateTimeOffset said, DateTimeOffset done) => (long)Math.Max(0, (done - said).TotalMilliseconds);

    // What a reader sees a stage called: the recorded name is the verb the code and diagram use, and the screen says "Analysis".
    public static string DisplayName(string stage)
        => stage == TurnTimings.Analyze ? "Analysis" : stage;

    public static string Seconds(long? ms)
        => ms is { } value ? (value / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s" : "—";

    // Ticks on whole clock seconds, a round step chosen so a stretch carries four at most.
    public static IReadOnlyList<double> TickOffsets(DateTimeOffset start, long length)
    {
        long[] steps = [1_000, 2_000, 5_000, 10_000, 15_000, 30_000, 60_000, 120_000, 300_000, 600_000, 900_000, 1_800_000, 3_600_000];
        long step = steps.FirstOrDefault(candidate => length / candidate <= 3, steps[^1]);
        long startMs = start.ToUnixTimeMilliseconds();
        long first = (startMs + step - 1) / step * step - startMs;
        var ticks = new List<double>();
        for (long at = first; at <= length; at += step)
            ticks.Add(at);
        return ticks;
    }

    // A span short enough to fit a narrow gap: seconds under a minute, whole minutes under an hour, then hours and minutes.
    public static string Short(long ms)
    {
        var span = TimeSpan.FromMilliseconds(ms);
        if (span < TimeSpan.FromMinutes(1))
            return Seconds(ms);
        if (span < TimeSpan.FromHours(1))
            return $"{(int)Math.Round(span.TotalMinutes)} min";
        return span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min";
    }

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

// A turn's time on one clock: where its axis starts, and its rows, Real time then Async.
public sealed record TurnTimeline(DateTimeOffset Start, IReadOnlyList<TimelineRow> Rows)
{
    private const long CutPastMs = 60_000;

    // The stretches of the clock the chart draws, each at its own scale with the gap before it cut out, so a 0.2 s step is seen beside a 600 s one: one where Real-Time
    // ends before what follows begins, and after that one wherever nothing ran for a minute.
    public IReadOnlyList<TimelineStretch> Stretches()
    {
        var stretches = new List<TimelineStretch>();
        if (Rows[0].Steps.Count > 0)
            stretches.Add(new(0, Rows[0].Steps.Max(step => step.StartMs + step.Ms)));
        bool realAlone = stretches.Count > 0;
        foreach (var step in Rows.Skip(1).SelectMany(row => row.Steps).OrderBy(step => step.StartMs))
        {
            long end = step.StartMs + step.Ms;
            if (stretches.Count == 0)
                stretches.Add(new(0, end));
            else if (step.StartMs - stretches[^1].ToMs is var gap && (realAlone ? gap > 0 : gap >= CutPastMs))
                stretches.Add(new(step.StartMs, end));
            else
                stretches[^1] = stretches[^1] with { ToMs = Math.Max(stretches[^1].ToMs, end) };
            realAlone = false;
        }
        return stretches;
    }
}

// One stretch of a turn's clock, from and to in milliseconds after the axis' start.
public sealed record TimelineStretch(long FromMs, long ToMs);

// One row of a turn's time: its title with its total, and its steps.
public sealed record TimelineRow(string Title, IReadOnlyList<TimelineStep> Steps);

// One step on the clock: its name, where it began after the axis' start and how long it ran, both in milliseconds.
public sealed record TimelineStep(string Name, long StartMs, long Ms);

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
