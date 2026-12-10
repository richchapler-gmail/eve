using System;
using System.Collections.Generic;
using System.Linq;
using maas.Data;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace maas;

// One recorded exchange, shaped for the Transcripts tab.
// The prompt is the row's title, the response and packed prompt sit beneath it, and every other fact is a headed part of the footer.
public sealed class TranscriptRow
{
    // Chosen for a white background: 5.1:1 against #FFFFFFFF, above the 4.5:1 floor.
    private static readonly Brush ResponseBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x0E, 0x6B, 0x3F));

    // The field labels, and the packed prompt's own text. Grey and a size down, because a label is
    // scaffolding for the value beside it and must not compete with it for the eye.
    private static Brush LabelBrush => StyleBrushes.Named("HintBrush");
    private static Brush PackedBrush => StyleBrushes.Named("SecondaryTextBrush");

    private TranscriptRow(TranscriptExchange exchange, double pixelsPerSecond, TimeSpan? usual)
    {
        _usual = usual;
        Timestamp = exchange.Timestamp;
        Prompt = exchange.Prompt;
        PromptDisplay = TranscriptPlaceholders.Prompt(exchange.Prompt, exchange.Pasted);
        PackedPrompt = exchange.PackedPrompt;
        Response = exchange.Response;
        PackerVersion = exchange.PackerVersion;
        PackedPromptChars = exchange.PackedPromptChars;
        ConversationId = exchange.ConversationId;
        ExchangeId = exchange.ExchangeId;
        TurnId = exchange.TurnId;
        Channel = exchange.Channel;
        Source = exchange.Source;
        Analyze = exchange.Analyze;
        Model = exchange.Model;
        Timing = exchange.Timing;
        PromptSummary = exchange.PromptSummary;
        UserId = exchange.UserId;
        UserDisplayName = exchange.UserDisplayName;
        AppVersion = exchange.AppVersion;
        ResponseSummary = exchange.ResponseSummary;
        PromptChunks = exchange.PromptChunks;
        (AskedSummary, AnsweredSummary) = TurnSummary.Halves(exchange.TurnSummary);
        ResponseChunks = exchange.ResponseChunks;
        PromptEntities = exchange.PromptEntities;
        ResponseEntities = exchange.ResponseEntities;
        Vectors = exchange.Vectors;
        Timeline = TurnTimingAnalysis.Timeline(exchange.Timing, exchange.Timestamp, exchange.SummarizedAt, exchange.PackedPromptAt);
        FooterParts = BuildFooterParts();
    }

    public DateTimeOffset Timestamp { get; }

    public string Prompt { get; }

    // What was typed and what was attached, as the Prompt box shows it; a prompt with no words has no vector, so its cell is hidden.
    public string PromptDisplay { get; }
    public Visibility PromptVectorVisibility => Prompt.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string PackedPrompt { get; }

    public string Response { get; }

    public string PackerVersion { get; }

    public int PackedPromptChars { get; }

    public string ConversationId { get; }

    public string ExchangeId { get; }

    public string TurnId { get; }

    public string Channel { get; }

    public string Source { get; }

    // The analysis summary as the function packed it, carried whole rather than reassembled, so the tab
    // and the chat bubble cannot word the same turn two ways.
    public string Analyze { get; }

    public string Model { get; }

    public RecordedTurnTiming Timing { get; }

    // Each speaker's summary, or that it has not been made yet, so the row says what embed_turn has produced and what it has not.
    public string PromptSummary { get; }
    public string ResponseSummary { get; }
    public string UserId { get; }
    public string UserDisplayName { get; }
    public string AppVersion { get; }

    // A summary missing on a turn recorded or sent to Summarize in the last few minutes is being made, so it spins rather than reads pending.
    private static readonly Dictionary<string, DateTimeOffset> SentToSummarize = new(StringComparer.Ordinal);
    private readonly TimeSpan? _usual;

    public static void MarkSentToSummarize(string exchangeId) => SentToSummarize[exchangeId] = DateTimeOffset.UtcNow;

    private bool Summarizing => !Summarized && (DateTimeOffset.UtcNow - Timestamp < TranscriptExchange.StillSummarizing
        || (SentToSummarize.TryGetValue(ExchangeId, out var sent) && DateTimeOffset.UtcNow - sent < TranscriptExchange.StillSummarizing));
    public Visibility SummarizingVisibility => Summarizing ? Visibility.Visible : Visibility.Collapsed;
    private string SummarizingText => _usual is { } usual ? $"Summarizing: usually {Math.Max(1, (int)Math.Round(usual.TotalSeconds))}s" : "Summarizing";

    // Summarize shows on a turn whose summaries are not made, so a turn from before summarization can be made whole to test with.

    // Summarizing ran when either side has a summary or a summary vector; a side still empty then had no chunks to keep, and is not pending.
    private bool Summarized => PromptSummary.Length > 0 || ResponseSummary.Length > 0 || Vectors.Summarized;
    public TranscriptVectors Vectors { get; }
    // "pending", the word for a step that runs after the turn is recorded and has not run yet.
    public const string Pending = TranscriptVectors.Pending;
    // A summary is its chunks one to a line as the model wrote them, shown on one line set apart by pipes, as every list on the page is.
    public string PromptSummaryDisplay => PromptSummary.Length > 0 ? SummaryLine(PromptSummary) : Missing;
    public string ResponseSummaryDisplay => ResponseSummary.Length > 0 ? SummaryLine(ResponseSummary) : Missing;
    public Visibility PromptSummarizingVisibility => PromptSummary.Length == 0 ? SummarizingVisibility : Visibility.Collapsed;
    public Visibility ResponseSummarizingVisibility => ResponseSummary.Length == 0 ? SummarizingVisibility : Visibility.Collapsed;
    // A summary with no text has no vector to show, and its box already says why, so the cell beside it would only repeat it; a summary shown as its
    // chunks needs no cell, its count being on its label and each chunk's vector on its pill.
    public Visibility PromptSummaryVectorVisibility => PromptSummary.Length > 0 && PromptChunks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResponseSummaryVectorVisibility => ResponseSummary.Length > 0 && ResponseChunks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    // How many chunks, on the label, "└ Chunks (11)", so the box keeps its width for the chunks.
    public string PromptChunksLabel => ChunksLabel(PromptChunks.Count);
    public string ResponseChunksLabel => ChunksLabel(ResponseChunks.Count);
    private static string ChunksLabel(int count) => count > 0 ? $"└ Chunks ({count})" : "└ Chunks";
    public string PromptSummaryCell => Vectors.PromptSummaryCell;
    public string ResponseSummaryCell => Vectors.ResponseSummaryCell;

    // Each speaker's chunks, a pill each with its own vector on its hover, wrapping across the summary's box; a turn summarized before them shows its
    // one-line summary instead.
    public IReadOnlyList<ChunkShown> PromptChunks { get; }

    // The turn's summary split under each side, what was asked under Prompt and what was answered under Response.
    public string AskedSummary { get; }
    public string AnsweredSummary { get; }
    // Each side's summary box is always shown, a placeholder in grey with a spinner while it is made, so the turn's shape never changes as it fills.
    private bool TurnSummarized => AskedSummary.Length > 0 || AnsweredSummary.Length > 0 || Summarized;
    public string AskedSummaryDisplay => TranscriptPlaceholders.Summary(AskedSummary, TurnSummarized, Summarizing);
    public string AnsweredSummaryDisplay => TranscriptPlaceholders.Summary(AnsweredSummary, TurnSummarized, Summarizing);
    // Each side's summary as pills, a fact each, the standard ones; the placeholder text stands in while there are none.
    public IReadOnlyList<string> AskedSummaryPills => SummaryPills(AskedSummary);
    public IReadOnlyList<string> AnsweredSummaryPills => SummaryPills(AnsweredSummary);
    public Visibility AskedSummaryPillsVisibility => AskedSummaryPills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AnsweredSummaryPillsVisibility => AnsweredSummaryPills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AskedSummaryTextVisibility => AskedSummaryPills.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AnsweredSummaryTextVisibility => AnsweredSummaryPills.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    private static IReadOnlyList<string> SummaryPills(string half) => TranscriptPlaceholders.SummaryFacts(half);
    public Brush TurnSummaryForeground => AskedSummary.Length > 0 || AnsweredSummary.Length > 0 ? StyleBrushes.Named("TextBrush") : LabelBrush;
    public Visibility TurnSummarizingVisibility => AskedSummary.Length == 0 && AnsweredSummary.Length == 0 ? SummarizingVisibility : Visibility.Collapsed;
    public IReadOnlyList<ChunkShown> ResponseChunks { get; }
    public IReadOnlyList<EntityShown> PromptEntities { get; }
    public IReadOnlyList<EntityShown> ResponseEntities { get; }
    public Visibility PromptEntitiesVisibility => PromptEntities.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResponseEntitiesVisibility => ResponseEntities.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PromptEntitiesEmptyVisibility => PromptEntities.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResponseEntitiesEmptyVisibility => ResponseEntities.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string PromptEntitiesText => EntitiesText(PromptEntities);
    public string ResponseEntitiesText => EntitiesText(ResponseEntities);
    private static string EntitiesText(IReadOnlyList<EntityShown> entities)
        => entities.Count == 0 ? "No nouns or places found" : string.Join("\n", entities.Select(entity => entity.Line));
    public Visibility PromptChunksVisibility => PromptChunks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ResponseChunksVisibility => ResponseChunks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PromptSummaryTextVisibility => PromptChunks.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ResponseSummaryTextVisibility => ResponseChunks.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
    private string Missing => Summarized ? TranscriptVectors.NoFacts : Summarizing ? SummarizingText : Pending;

    private static string SummaryLine(string summary) => TranscriptLanes.OneLine(summary);
    public Brush PromptSummaryForeground => PromptSummary.Length > 0 ? PackedBrush : LabelBrush;
    public Brush ResponseSummaryForeground => ResponseSummary.Length > 0 ? PackedBrush : LabelBrush;

    public Brush ResponseForeground => ResponseBrush;

    public string DisplayTimestamp => DisplayClock.Format(Timestamp, "MMMM d, yyyy h:mm tt");


    public bool HasPackedPrompt => !string.IsNullOrEmpty(PackedPrompt);

    // The kept report in its two halves: what the model was sent in the Packed Prompt box, and why each memory was packed, the times and what
    // failed in the Why box under it.
    private (string Sent, string NotSent) Halves => maas.Data.PackedPromptReport.Halves(maas.Data.PackedPromptReport.WithoutHeading(PackedPrompt));

    public string PackedPromptDisplay => HasPackedPrompt ? RunReview.PackedMarkdown(PackedMemories.Lead(PackedInstructions.Without(Halves.Sent))) : PackedPromptEmptyText;
    public IReadOnlyList<PackedMemoryShown> PackedMemoryPills => HasPackedPrompt ? maas.Data.PackedMemoryPills.Of(Halves.Sent) : [];
    public Visibility PackedMemoriesVisibility => PackedMemoryPills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PackedPromptTextVisibility => PackedPromptDisplay.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    // The instructions packed, a pill each above the rest of the Packed Prompt, each at most half the box wide and whole on hover.
    public IReadOnlyList<string> PackedInstructionPills => HasPackedPrompt ? PackedInstructions.Of(Halves.Sent) : [];
    public Visibility PackedInstructionsVisibility => PackedInstructionPills.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    // Markdown comes off for display only, so the stored response stays the evidence of what the model returned.
    private string ResponseText => MarkdownPlainText.Strip(Response);

    public string ResponseDisplay => ResponseText;

    // The value brush greys out when the value is a statement about absence rather than a value.
    public Brush PackedPromptValueForeground => HasPackedPrompt ? PackedBrush : LabelBrush;

    // Says which of the two empty cases this is, rather than leaving a blank where a value goes.
    public string PackedPromptEmptyText => TranscriptPlaceholders.PackedPromptMissing(!string.IsNullOrEmpty(PackerVersion));

    // Each memory recall weighed, packed or the next left out, a bar its score long beside what it scored by words and by meaning; read from the
    // Why text the turn keeps, so the scores are seen at a glance and the arithmetic is in Why.
    public IReadOnlyList<ScoreRowView> ScoreRows
    {
        get
        {
            var memories = PackedMemories.Read(Halves.Sent);
            return RecallScoreLines.Read(Halves.NotSent).Select(line => ScoreRowView.Of(line, What(line, memories))).ToList();
        }
    }

    // What a score line pulled, as a pill reads it: a chunk's kind or transcript, and its first words.
    private static (string Kind, string Text) What(RecallScoreLine line, IReadOnlyList<PackedMemory> memories)
    {
        if (!line.Packed)
            return (line.IsFact ? "fact" : "transcript", line.Text);
        int place = int.TryParse(line.Name.Replace("Memory ", string.Empty, StringComparison.Ordinal), out int number) ? number : 0;
        if (memories.FirstOrDefault(memory => memory.Place == place) is not { } memory)
            return (line.IsFact ? "fact" : "transcript", string.Empty);
        if (memory.IsChunk && memory.Lines[0].Split(" · ", 3) is { Length: 3 } parts)
            return (parts[1], parts[2]);
        return ("transcript", memory.Rows.FirstOrDefault().Said ?? string.Empty);
    }
    public Visibility ScoresVisibility => ScoreRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string ScoresText => string.Join("\n", ScoreRows.Select(row => $"{row.Name}  {(row.Tier.Length > 0 ? row.Tier + " " : string.Empty)}{row.Kind}: {row.Pulled}  {row.Text}"
        + (row.Equation.Length > 0 ? $"\n    {row.Equation}" : string.Empty)));

    // Each side's chunks as text, a line each, for the box's overlay.
    public string PromptChunksText => string.Join("\n", PromptChunks.Select(chunk => $"{chunk.Kind}  {chunk.Chunk}"));
    public string ResponseChunksText => string.Join("\n", ResponseChunks.Select(chunk => $"{chunk.Kind}  {chunk.Chunk}"));

    public string WhyBrief => Halves.NotSent is { Length: > 0 } why ? TranscriptPlaceholders.WhyBrief(why) : TranscriptPlaceholders.WhyPacked(HasPackedPrompt);
    public string WhyAndScoresText => ScoresText.Length > 0 ? $"{WhyBrief}\n\n{ScoresText}" : WhyBrief;
    public Brush WhyPackedForeground => Halves.NotSent.Length > 0 ? PackedBrush : LabelBrush;

    // The headline and its bar beside the prompt, to the page's one scale.
    public string Headline => TurnTimingAnalysis.Seconds(TurnTimingAnalysis.AnswerMs(Timing));

    // Where the turn's time went on one clock: what the answer waited on, and what ran after it.
    public TurnTimeline Timeline { get; }

    public Visibility TimingVisibility => Timing.HasTimings ? Visibility.Visible : Visibility.Collapsed;

    // What the turn recorded of how it ran, its Analysis and timings, each under its header; who, when and where it was are not the transcript's
    // point and are left out.
    public IReadOnlyList<HeaderedPart> FooterParts { get; }

    // The facts line shows only when it holds something, so the gap above the timeline is the sections' gap and no wider.
    public Visibility FooterPartsVisibility => FooterParts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;


    private IReadOnlyList<HeaderedPart> BuildFooterParts()
    {
        var parts = new List<HeaderedPart>();

        // Analysis and Timing only where the turn recorded them: a turn that never will is not told it is waiting.
        if (!string.IsNullOrWhiteSpace(Analyze))
            parts.Add(new(TurnTimingAnalysis.DisplayName(TurnTimings.Analyze), Analyze));

        return parts;
    }

    // The packed prompt is deliberately not in the clipboard line: a row copies as the exchange, and the packed prompt is an artefact of the memory layer.
    // What is copied is what is read, through the same strip the row displays.
    public string ToClipboardLine() => $"{DisplayTimestamp}\t{Prompt}\t{ResponseText}";

    // pixelsPerSecond is the page's one scale, so two rows' bars compare by eye.
    public static TranscriptRow From(TranscriptExchange exchange, double pixelsPerSecond, TimeSpan? usualSummarizing = null) =>
        new(exchange, pixelsPerSecond, usualSummarizing);
}

// One score line on the Transcript page: whose it is, a bar its score long, packed in the box blue and left out in grey, its numbers, and a pill of
// what it pulled, its kind and its first words.
public sealed record ScoreRowView(string Name, double BarWidth, Brush Bar, string Text, string Kind, string Pulled)
{
    // Recall reads Bronze chunks alone until it reads Silver, so every chunk it weighs is Bronze; a transcript has no tier.
    public string Tier => Kind == "transcript" ? string.Empty : ChunkTiers.Bronze;
    public Microsoft.UI.Xaml.Visibility TierVisibility => Tier.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Brush TierBrush => ChunkTierBrushConverter.Of(Tier);

    public const double FullBar = 160;
    private const int PulledLength = 60;

    // "W = … | P = … | S = max(W, P) = " drawn as Words (W), Meaning (P) and Score (S), each name bold, then the score on its own, set large
    // where the sum is small; an equation not in that shape is drawn as written.
    public string Equation { get; init; } = string.Empty;
    private (string Words, string Meaning, string Formula, string Score)? Parts => RecallEquation.Parts(Equation);
    private int ScoreAt => Equation.LastIndexOf("= ", StringComparison.Ordinal);
    public string WordsLabel => Parts is null ? string.Empty : "Words (W) ";
    public string EquationBody => Parts is { } parts ? parts.Words : ScoreAt < 0 ? Equation : Equation[..(ScoreAt + 2)];
    public string MeaningLabel => Parts is null ? string.Empty : "  |  Meaning (M) ";
    public string MeaningBody => Parts?.Meaning ?? string.Empty;
    public string ScoreLabel => Parts is null ? string.Empty : "  |  Score (S) ";
    // The equation's P, the prompt's closeness, is shown as M for Meaning, its name on the page; the text a turn keeps is not changed.
    public string ScoreFormula => Parts?.Formula.Replace("max(W, P)", "max(W, M)", StringComparison.Ordinal) ?? string.Empty;
    public string EquationScore => Parts is { } parts ? parts.Score : ScoreAt < 0 ? string.Empty : Equation[(ScoreAt + 2)..];
    public Microsoft.UI.Xaml.Visibility EquationVisibility => Equation.Length > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public static ScoreRowView Of(RecallScoreLine line, (string Kind, string Text) pulled) => new(
        line.Name,
        System.Math.Clamp(line.Score, 0, 1) * FullBar,
        line.Packed ? StyleBrushes.Named("BoxBrush") : StyleBrushes.Named("BarBorderBrush"),
        Numbers(line),
        pulled.Kind,
        pulled.Text.Length <= PulledLength ? pulled.Text : pulled.Text[..PulledLength].TrimEnd() + "…") { Equation = line.Equation };

    // Its two scores, the bigger first, the words' as the sum that made it, "words 5.84 ÷ 7.42 = 0.79 · meaning 0.40"; a memory left out says why last.
    private static string Numbers(RecallScoreLine line)
    {
        string words = line.WordsSum.Length > 0 ? $"words {line.WordsSum} = {Score(line.Words)}" : $"words {Score(line.Words)}";
        string meaning = $"meaning {Score(line.Meaning)}";
        var parts = (line.Words ?? 0) >= (line.Meaning ?? 0) ? new List<string> { words, meaning } : new List<string> { meaning, words };
        if (!line.Packed)
            parts.Add(line.Won);
        return string.Join(" · ", parts);
    }

    private static string Score(double? value) => value is double number ? number.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "not kept";
}
