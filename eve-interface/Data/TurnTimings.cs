using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json.Nodes;

namespace maas.Data;

// One stage or step of a turn, placed on the turn's clock: StartMs from the moment the prompt was complete, Ms its own length.
// Stages that overlap overlap here too, which is how parallel work shows as saved time rather than vanishing into a total.
public sealed record TimingSpan(string Stage, string Step, long StartMs, long Ms);

// Every stage a turn passes through, timed on one clock that starts when the prompt is complete, the same on both channels.
// eve-documentation/DECISIONS.md#decision-every-turn-records-its-timings
public sealed class TurnTimings
{
    public const string Analyze = "Analyze";
    public const string Enrich = "Enrich";
    public const string Submit = "Submit";
    public const string Synthesize = "Synthesize";
    public const string Deliver = "Deliver";

    // Desktop only: the Raw and Transcript memory parameters it waits for, and the price read, both before Deliver.
    public const string MemoryParameters = "Memory parameters";
    public const string Pricing = "Pricing";

    // Inside Submit, the first text from the model; the first sentence and Deliver's silences are a phone turn's, kept so turns recorded when
    // Eve had a phone still read.
    public const string FirstWord = "first word";
    public const string FirstSentence = "first sentence";
    public const string Silence = "silence";

    private readonly Func<long> _now;
    private readonly List<TimingSpan> _spans = [];

    public TurnTimings()
    {
        var clock = Stopwatch.StartNew();
        _now = () => clock.ElapsedMilliseconds;
    }

    // A clock a test can move by hand.
    public TurnTimings(Func<long> now) => _now = now ?? throw new ArgumentNullException(nameof(now));

    public long Now => _now();

    // When the answer first reached the person, on screen.
    public long? PromptToAnswerMs { get; private set; }

    public IReadOnlyList<TimingSpan> Spans
    {
        get
        {
            lock (_spans)
                return _spans.OrderBy(span => span.StartMs).ThenBy(span => span.Stage, StringComparer.Ordinal).ToArray();
        }
    }

    public void Add(string stage, string step, long startMs, long ms)
    {
        lock (_spans)
            _spans.Add(new TimingSpan(stage, step ?? string.Empty, Math.Max(0, startMs), Math.Max(0, ms)));
    }

    // Ends a stage begun at startMs, which the caller read from Now when the stage began.
    public void End(string stage, long startMs) => Add(stage, string.Empty, startMs, Now - startMs);

    public void AnswerReached() => PromptToAnswerMs ??= Now;

    // What PrepareConversation had done when this turn began, so a first turn can be compared with and without it.
    public JsonObject? Prepare { get; set; }

    // A phone turn's wait before this clock started, read from turns recorded when Eve had a phone; the app never sets it.
    // The pause is the setting Voice Live waits out after the caller's last word; the other two are measured.
    public BeforeTheClock? Before { get; set; }

    public const string OutsideTheFunction = "outside the function";

    // Enrich's steps are timed by its own clock, from its own start, so they are placed from where the call began;
    // whatever the call took beyond the function's own total is one span after them, so the hop is not lost.
    public void AddEnrichSteps(long enrichStartMs, maas.Providers.Enrichment? enrichment)
    {
        if (enrichment is not null)
            AddEnrichSteps(enrichStartMs, enrichment.Steps, enrichment.FunctionMilliseconds, enrichment.RoundTrip);
    }

    public void AddEnrichSteps(long enrichStartMs, IEnumerable<maas.Providers.EnrichStep> steps, long? functionMs, TimeSpan roundTrip)
    {
        foreach (var step in steps ?? Array.Empty<maas.Providers.EnrichStep>())
        {
            if (step.Milliseconds is not { } ms)
                continue;

            Add(Enrich, step.Name, enrichStartMs + (step.StartMilliseconds ?? 0), ms);
        }

        if (functionMs is { } inside)
            Add(Enrich, OutsideTheFunction, enrichStartMs + inside, (long)roundTrip.TotalMilliseconds - inside);
    }

    // The shape Payload.Timings holds: the headline number, then every span on the turn's clock.
    public JsonObject ToJson()
    {
        var spans = new JsonArray();
        foreach (var span in Spans)
        {
            spans.Add(new JsonObject
            {
                ["Stage"] = span.Stage,
                ["Step"] = span.Step,
                ["StartMs"] = span.StartMs,
                ["Ms"] = span.Ms
            });
        }

        return new JsonObject
        {
            ["PromptToAnswerMs"] = PromptToAnswerMs,
            ["Spans"] = spans,
            ["Prepare"] = Prepare?.DeepClone(),
            ["Before"] = Before is { } before
                ? new JsonObject
                {
                    ["TurnPauseMs"] = before.TurnPauseMs,
                    ["TranscribeMs"] = before.TranscribeMs,
                    ["QueuedMs"] = before.QueuedMs
                }
                : null
        };
    }
}

// A phone turn's wait before the turn's clock, from when Eve had a phone: the silence Voice Live waits for, from speech stopping to the transcript arriving,
// and from the transcript to the clock starting. TranscribeMs is null when no speech_stopped was seen for the turn.
public sealed record BeforeTheClock(long TurnPauseMs, long? TranscribeMs, long QueuedMs);
